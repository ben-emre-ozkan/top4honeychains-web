using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PhoneNumbers;
using TOP4HoneyChains.Web.Services.Assistant.Model;

namespace TOP4HoneyChains.Web.Services.Assistant.Privacy
{
    // An alias of the conversation: alias -> entity key and field, never the value (brief section 5)
    public sealed record AliasEntry(string Alias, char Kind, EntityRef Entity, string Field);

    // A hit of the last gate: which kind of value and which field, never the value
    public sealed record GateHit(char Kind, string Field);

    public class LastGateException : Exception
    {
        public LastGateException(IReadOnlyList<GateHit> hits) : base("The last gate blocked a request to the model provider.") => Hits = hits;
        public IReadOnlyList<GateHit> Hits { get; }
    }

    // The alias vault of one conversation, for one request (docs/design/assistant.md 4):
    //   Out  - personal values in tool results become aliases (Alias)
    //   In   - the user's text is matched against the scope directory, then the detectors run (AliasIncoming)
    //   Back - aliases in tool arguments resolve to entities (Resolve); aliases in replies become real values after the page's
    //          read check (Reveal)
    //   Last gate - every request body is scanned for the real values known to the conversation and the scope (Check)
    public sealed class AliasVault : IRequestGate
    {
        public const char Open = '⟦';
        public const char Close = '⟧';
        private static readonly Regex AliasPattern = new(@"⟦([PTENL])(\d{1,5})⟧", RegexOptions.CultureInvariant);

        private static readonly Regex EmailPattern = new(@"(?<![\w.+-])[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}(?![\w-])", RegexOptions.CultureInvariant);
        private static readonly Regex IdentityPattern = new(@"(?<!\d)[1-9]\d{10}(?!\d)", RegexOptions.CultureInvariant);
        // business numbers (TR-BEE-2026-000123, TR-BEE-TEST-000001, TR-BEE-DEMO-000001), registry numbers (TR + plate + 10 digits,
        // demo AR-DEMO-000123) and consumer pseudonyms (C-XXXXXX)
        private static readonly Regex BusinessPattern = new(@"(?<![\w-])[A-Za-z]{2}-BEE-(?:\d{4}|DEMO|TEST)-\d{6}(?![\w-])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex RegistryPattern = new(@"(?<![\w-])(?:TR\s?(?:0[1-9]|[1-7]\d|8[01])\s?\d{10}|(?:AR|PL|LV)-DEMO-\d{6})(?![\w-])", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex PseudonymPattern = new(@"(?<![\w-])C-[A-HJ-NP-Z2-9]{6}(?![\w-])", RegexOptions.CultureInvariant);
        private static readonly PhoneNumberUtil Phones = PhoneNumberUtil.GetInstance();

        private readonly object _lock = new();
        private readonly ScopeDirectory _scope;
        private readonly Dictionary<string, AliasEntry> _byAlias = new(StringComparer.Ordinal);
        private readonly Dictionary<(EntityRef, string), string> _byEntity = new();
        private readonly Dictionary<char, int> _next = new();
        private readonly List<AliasEntry> _added = new();
        // values of Typed aliases: memory only, this request only
        private readonly Dictionary<string, string> _typed = new(StringComparer.Ordinal);
        private readonly List<(string Value, char Kind, string Field, MatchMode Mode)> _gateExtra = new();

        public AliasVault(ScopeDirectory scope, IEnumerable<AliasEntry>? existing = null)
        {
            _scope = scope;
            foreach (var e in existing ?? Array.Empty<AliasEntry>())
                Remember(e);
        }

        public ScopeDirectory Scope => _scope;

        // aliases created during this request, to be stored
        public IReadOnlyList<AliasEntry> Added
        {
            get { lock (_lock) return _added.ToList(); }
        }

        public IReadOnlyCollection<AliasEntry> All
        {
            get { lock (_lock) return _byAlias.Values.ToList(); }
        }

        private void Remember(AliasEntry e)
        {
            _byAlias[e.Alias] = e;
            if (e.Entity.Type != EntityTypes.Typed)
                _byEntity[(e.Entity, e.Field)] = e.Alias;
            if (int.TryParse(e.Alias.AsSpan(2, e.Alias.Length - 3), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                _next[e.Kind] = Math.Max(_next.GetValueOrDefault(e.Kind), n);
        }

        // ---------------------------------------------------------------- out

        public static string BaseField(string field) => field.Split(':')[0];

        public string Alias(EntityRef entity, string field, char kind)
        {
            field = BaseField(field);
            lock (_lock)
            {
                if (_byEntity.TryGetValue((entity, field), out var existing))
                    return existing;
                var n = _next.GetValueOrDefault(kind) + 1;
                _next[kind] = n;
                var alias = $"{Open}{kind}{n.ToString(CultureInfo.InvariantCulture)}{Close}";
                var entry = new AliasEntry(alias, kind, entity, field);
                Remember(entry);
                _added.Add(entry);
                return alias;
            }
        }

        public string Link(string routeKey) => Alias(new EntityRef(EntityTypes.Route, routeKey), Fields.Link, AliasKinds.Link);

        private string Typed(string value, char kind, string field)
        {
            lock (_lock)
            {
                var known = _typed.FirstOrDefault(t => t.Value == value && _byAlias[t.Key].Kind == kind).Key;
                if (known != null)
                    return known;
            }
            var alias = Alias(new EntityRef(EntityTypes.Typed, Guid.NewGuid().ToString("N")), field, kind);
            lock (_lock)
            {
                _typed[alias] = value;
                _gateExtra.Add((value, kind, field, kind == AliasKinds.Phone ? MatchMode.Phone : MatchMode.Token));
            }
            return alias;
        }

        // ---------------------------------------------------------------- in

        // The user's message with the people of the scope and every detected personal value replaced by aliases
        public string AliasIncoming(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;
            var folded = TurkishFold.Fold(text);
            var spans = new List<(int Start, int Length, string Alias)>();
            bool Free(int start, int length) => spans.All(s => start + length <= s.Start || start >= s.Start + s.Length);

            // longest values first, so a full name wins over its surname
            foreach (var group in _scope.Entries.Where(e => e.Mode != MatchMode.Phone).GroupBy(e => TurkishFold.Words(e.Value)).OrderByDescending(g => g.Key.Length))
            {
                var key = group.Key;
                if (key.Length < 3)
                    continue;
                var entities = group.Select(e => e.Entity).Distinct().ToList();
                var first = group.First();
                foreach (var (start, length) in Find(folded, key, first.Mode))
                {
                    if (!Free(start, length))
                        continue;
                    if (first.Mode == MatchMode.Surname && !char.IsUpper(text[start]))
                        continue;
                    // a surname shared by several people cannot name one of them: it is still hidden, without an entity
                    var alias = entities.Count == 1 ? Alias(entities[0], first.Field, first.Kind) : Typed(text.Substring(start, length), first.Kind, BaseField(first.Field));
                    spans.Add((start, length, alias));
                }
            }

            foreach (var e in _scope.Entries.Where(e => e.Mode == MatchMode.Phone))
                foreach (var (start, length) in FindPhone(text, e.Value))
                    if (Free(start, length))
                        spans.Add((start, length, Alias(e.Entity, e.Field, e.Kind)));

            // detectors: values the scope does not know
            void Detect(Regex pattern, char kind, string field)
            {
                foreach (Match m in pattern.Matches(text))
                    if (Free(m.Index, m.Length))
                        spans.Add((m.Index, m.Length, KnownOrTyped(m.Value, kind, field)));
            }
            Detect(EmailPattern, AliasKinds.Email, Fields.Email);
            Detect(BusinessPattern, AliasKinds.Number, Fields.BusinessNumber);
            Detect(RegistryPattern, AliasKinds.Number, Fields.RegistryNumber);
            Detect(PseudonymPattern, AliasKinds.Person, Fields.Pseudonym);
            foreach (var m in PhoneMatches(text))
                if (Free(m.Start, m.Length))
                    spans.Add((m.Start, m.Length, KnownOrTyped(m.Value, AliasKinds.Phone, Fields.Phone)));
            Detect(IdentityPattern, AliasKinds.Number, Fields.IdentityNumber);

            if (spans.Count == 0)
                return text;
            var sb = new StringBuilder(text);
            foreach (var s in spans.OrderByDescending(s => s.Start))
                sb.Remove(s.Start, s.Length).Insert(s.Start, s.Alias);
            return sb.ToString();
        }

        private string KnownOrTyped(string value, char kind, string field)
        {
            var match = kind == AliasKinds.Phone
                ? _scope.Entries.FirstOrDefault(e => e.Mode == MatchMode.Phone && SamePhone(e.Value, value))
                : _scope.Entries.FirstOrDefault(e => e.Mode == MatchMode.Token && string.Equals(Normalize(e.Value), Normalize(value), StringComparison.Ordinal));
            return match != null ? Alias(match.Entity, match.Field, match.Kind) : Typed(value, kind, field);
        }

        private static string Normalize(string s) => TurkishFold.Fold(s.Replace(" ", ""));

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        // occurrences of a folded value in folded text at word boundaries; an apostrophe suffix (Yazıcı'nın) ends the word
        private static IEnumerable<(int Start, int Length)> Find(string folded, string value, MatchMode mode)
        {
            var tokenish = mode == MatchMode.Token;
            for (var i = folded.IndexOf(value, StringComparison.Ordinal); i >= 0; i = folded.IndexOf(value, i + 1, StringComparison.Ordinal))
            {
                var end = i + value.Length;
                var before = i == 0 ? ' ' : folded[i - 1];
                var after = end >= folded.Length ? ' ' : folded[end];
                var boundaryBefore = !IsWordChar(before) && !(tokenish && before is '.' or '-' or '@' or '+');
                var boundaryAfter = !IsWordChar(after) && !(tokenish && after is '@' or '-' or '+' || tokenish && after == '.' && end + 1 < folded.Length && IsWordChar(folded[end + 1]));
                if (boundaryBefore && boundaryAfter)
                    yield return (i, value.Length);
            }
        }

        private sealed record PhoneHit(int Start, int Length, string Value);

        private static IEnumerable<PhoneHit> PhoneMatches(string text)
        {
            List<PhoneHit> hits;
            try
            {
                hits = Phones.FindNumbers(text, "TR").Select(m => new PhoneHit(m.Start, m.RawString.Length, m.RawString)).ToList();
            }
            catch (Exception)
            {
                hits = new();
            }
            return hits;
        }

        private static string NationalDigits(string phone)
        {
            var digits = TurkishFold.Digits(phone);
            return digits.Length > 10 ? digits[^10..] : digits;
        }

        private static bool SamePhone(string a, string b)
        {
            var x = NationalDigits(a);
            return x.Length >= 7 && x == NationalDigits(b);
        }

        private static IEnumerable<(int Start, int Length)> FindPhone(string text, string phone) =>
            PhoneMatches(text).Where(m => SamePhone(phone, m.Value)).Select(m => (m.Start, m.Length));

        // ---------------------------------------------------------------- back

        public AliasEntry? Entry(string alias)
        {
            lock (_lock)
                return _byAlias.TryGetValue(alias.Trim(), out var e) ? e : null;
        }

        // An alias in a tool argument: the entity it stands for, only while it is in the scope (never a Typed or a Route alias)
        public EntityRef? Resolve(string alias)
        {
            var e = Entry(alias);
            if (e == null || e.Entity.Type is EntityTypes.Typed or EntityTypes.Route || !_scope.Contains(e.Entity))
                return null;
            return e.Entity;
        }

        public static bool IsAlias(string? s) => s != null && AliasPattern.IsMatch(s.Trim()) && AliasPattern.Match(s.Trim()).Length == s.Trim().Length;

        public static IEnumerable<string> AliasesIn(string text) => AliasPattern.Matches(text).Select(m => m.Value);

        // The real value behind an alias for the reply, or null when the user may not see it (then the page shows a neutral chip)
        public string? Reveal(string alias)
        {
            var e = Entry(alias);
            if (e == null || e.Kind == AliasKinds.Link)
                return null;
            if (e.Entity.Type == EntityTypes.Typed)
                lock (_lock)
                    return _typed.TryGetValue(alias, out var v) ? v : null;
            return _scope.Visible(e.Entity.Type) ? _scope.ValueOf(e.Entity, e.Field) : null;
        }

        // ---------------------------------------------------------------- last gate

        public void Check(string body)
        {
            var hits = Scan(body);
            if (hits.Count > 0)
                throw new LastGateException(hits);
        }

        public IReadOnlyList<GateHit> Scan(string body)
        {
            var hits = new List<GateHit>();
            var folded = TurkishFold.Fold(body);
            var words = WordNgrams(folded);
            var tokens = CompoundTokens(folded);
            HashSet<string>? phones = null;

            List<(string Value, char Kind, string Field, MatchMode Mode)> extra;
            lock (_lock)
                extra = _gateExtra.ToList();
            var candidates = _scope.Entries.Where(e => e.Mode != MatchMode.Surname)
                .Select(e => (e.Value, e.Kind, Field: BaseField(e.Field), e.Mode)).Concat(extra);
            foreach (var (value, kind, field, mode) in candidates)
            {
                var hit = mode switch
                {
                    MatchMode.FullName => words.Contains(TurkishFold.Words(value)),
                    MatchMode.Phone => (phones ??= DigitRuns(body)).Contains(NationalDigits(value)) && NationalDigits(value).Length >= 7,
                    _ => GateToken(value) is { } t && (tokens.Contains(t) || words.Contains(t))
                };
                if (hit && !hits.Contains(new GateHit(kind, field)))
                    hits.Add(new GateHit(kind, field));
            }
            return hits;
        }

        // user names shorter than 4 characters and role words are not gated (too many false alarms); numbers always are
        private static string? GateToken(string value)
        {
            var t = Normalize(value);
            return t.Length < 4 || ScopeDirectory.IsCommonWord(t) ? null : t;
        }

        private static HashSet<string> WordNgrams(string folded)
        {
            var words = new List<string>();
            var sb = new StringBuilder();
            foreach (var c in folded)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(c);
                else if (sb.Length > 0)
                {
                    words.Add(sb.ToString());
                    sb.Clear();
                }
            }
            if (sb.Length > 0)
                words.Add(sb.ToString());
            var set = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < words.Count; i++)
                for (var n = 1; n <= 4 && i + n <= words.Count; n++)
                    set.Add(string.Join(' ', words.Skip(i).Take(n)));
            return set;
        }

        private static HashSet<string> CompoundTokens(string folded)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            var sb = new StringBuilder();
            void Flush()
            {
                if (sb.Length > 0)
                    set.Add(sb.ToString().Trim('.', '-', '_', '+'));
                sb.Clear();
            }
            foreach (var c in folded)
            {
                if (char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '@' or '+')
                    sb.Append(c);
                else
                    Flush();
            }
            Flush();
            return set;
        }

        // runs of digits that may be split by spaces, dashes, dots, slashes or brackets, as national numbers (last 10 digits) and
        // every shorter tail of 7+ digits
        private static HashSet<string> DigitRuns(string body)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            var sb = new StringBuilder();
            void Flush()
            {
                var d = sb.ToString();
                for (var start = 0; start < d.Length; start++)
                    for (var len = 7; len <= 10 && start + len <= d.Length; len++)
                        set.Add(d.Substring(start, len));
                sb.Clear();
            }
            for (var i = 0; i < body.Length; i++)
            {
                var c = body[i];
                if (char.IsAsciiDigit(c))
                    sb.Append(c);
                else if (c is ' ' or '-' or '.' or '/' or '(' or ')' && sb.Length > 0 && i + 1 < body.Length && (char.IsAsciiDigit(body[i + 1]) || body[i + 1] is ' ' or '('))
                    continue;
                else if (sb.Length > 0)
                    Flush();
            }
            if (sb.Length > 0)
                Flush();
            return set;
        }
    }
}
