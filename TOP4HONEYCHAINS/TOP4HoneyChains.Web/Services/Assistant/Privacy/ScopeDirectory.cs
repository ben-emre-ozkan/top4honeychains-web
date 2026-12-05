using System.Text;

namespace TOP4HoneyChains.Web.Services.Assistant.Privacy
{
    public static class AliasKinds
    {
        public const char Person = 'P';
        public const char Phone = 'T';
        public const char Email = 'E';
        public const char Number = 'N';
        public const char Link = 'L';
    }

    public static class EntityTypes
    {
        public const string Beekeeper = "Beekeeper";
        public const string Member = "Member";
        public const string Consumer = "ConsumerFeedback";
        public const string Registration = "Registration";
        // a value found by a detector that the platform does not know: no key, the value lives only in memory for the request
        public const string Typed = "Typed";
        public const string Route = "Route";
    }

    public static class Fields
    {
        public const string Name = "Name";
        public const string UserName = "UserName";
        public const string Email = "Email";
        public const string Phone = "Phone";
        public const string BusinessNumber = "BusinessNumber";
        public const string RegistryNumber = "RegistryNumber";
        public const string Pseudonym = "Pseudonym";
        public const string IdentityNumber = "IdentityNumber";
        public const string Link = "Link";
    }

    public sealed record EntityRef(string Type, string Key);

    // How a value is recognised. FullName: the words in order; Surname: one word of 4+ letters, written with a capital, not a
    // common word (in user text only, never gated); Token: user names, e-mail addresses, numbers, pseudonyms (exact); Phone: digits.
    public enum MatchMode { FullName, Surname, Token, Phone }

    public sealed record ScopeEntry(EntityRef Entity, string Field, char Kind, string Value, MatchMode Mode);

    // Turkish-aware folding: İ, I, ı and i all become i; ş ğ ç ö ü â î û become ASCII; everything else is lower-cased. One character
    // in, one character out, so positions found in the folded text are positions in the original text.
    public static class TurkishFold
    {
        public static char Char(char c) => c switch
        {
            'İ' or 'I' or 'ı' or 'i' or 'Î' or 'î' => 'i',
            'Ş' or 'ş' => 's',
            'Ğ' or 'ğ' => 'g',
            'Ç' or 'ç' => 'c',
            'Ö' or 'ö' => 'o',
            'Ü' or 'ü' or 'Û' or 'û' => 'u',
            'Â' or 'â' => 'a',
            '’' or 'ʼ' or '‘' => '\'',
            _ => char.ToLowerInvariant(c)
        };

        public static string Fold(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
                sb.Append(Char(c));
            return sb.ToString();
        }

        // the words of a name, folded, single spaces
        public static string Words(string s) =>
            string.Join(' ', Fold(s).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        public static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());
    }

    // The personal values the active membership may come across (docs/design/assistant.md 4): members of the organization, its
    // beekeepers and the pseudonyms of its consumer feedback. Built per membership, kept in memory only.
    public sealed class ScopeDirectory
    {
        // words that are also surnames but ordinary words of the domain or the language; never matched alone
        private static readonly HashSet<string> CommonWords = new(StringComparer.Ordinal)
        {
            "ari", "bal", "cicek", "kovan", "petek", "polen", "nektar", "yayla", "orman", "toprak", "deniz", "yildiz", "gunes", "bahar",
            "kaya", "demir", "celik", "tas", "dag", "bulut", "yagmur", "kar", "ay", "yil", "akin", "aydin", "ozel", "yeni", "temiz",
            "gul", "lale", "nergis", "kiraz", "erik", "uzum", "elma", "test", "demo", "batch", "honey", "sample", "staff", "admin"
        };

        private readonly Dictionary<(EntityRef, string), ScopeEntry> _byField = new();
        private readonly List<ScopeEntry> _entries = new();
        private readonly HashSet<string> _visibleTypes;

        private readonly object _lock = new();

        public ScopeDirectory(IEnumerable<ScopeEntry> entries, IEnumerable<string> visibleTypes)
        {
            Add(entries);
            _visibleTypes = visibleTypes.ToHashSet(StringComparer.Ordinal);
        }

        public static ScopeDirectory Empty => new(Array.Empty<ScopeEntry>(), Array.Empty<string>());

        // A tool that shows a person found by the platform's own lookup (e.g. the delivery form's beekeeper search) adds them, so
        // the reply can show the value and the last gate knows it
        public void Add(IEnumerable<ScopeEntry> entries)
        {
            lock (_lock)
                foreach (var e in entries)
                {
                    if (string.IsNullOrWhiteSpace(e.Value) || _byField.ContainsKey((e.Entity, e.Field)))
                        continue;
                    _entries.Add(e);
                    _byField[(e.Entity, e.Field)] = e;
                }
        }

        public IReadOnlyList<ScopeEntry> Entries
        {
            get { lock (_lock) return _entries.ToList(); }
        }

        // the value of an entity's field, while the entity is in the scope
        public string? ValueOf(EntityRef entity, string field)
        {
            lock (_lock)
                return _byField.TryGetValue((entity, field), out var e) ? e.Value : null;
        }

        public bool Contains(EntityRef entity)
        {
            lock (_lock)
                return _entries.Any(e => e.Entity == entity);
        }

        // the entity whose field has this exact value (e.g. the consumer behind a pseudonym)
        public EntityRef? EntityOf(string type, string field, string value)
        {
            lock (_lock)
                return _entries.FirstOrDefault(e => e.Entity.Type == type && e.Field == field && e.Value == value)?.Entity;
        }

        // whether the role may read this kind of person on a page (the real value is shown in replies; otherwise a neutral chip)
        public bool Visible(string entityType) => _visibleTypes.Contains(entityType);

        public static bool IsCommonWord(string folded) => CommonWords.Contains(folded);

        // The entries a person contributes: the full name in both orders and the surname alone
        public static IEnumerable<ScopeEntry> Person(EntityRef entity, string? first, string? last)
        {
            first = first?.Trim();
            last = last?.Trim();
            if (!string.IsNullOrEmpty(first) && !string.IsNullOrEmpty(last))
            {
                yield return new ScopeEntry(entity, Fields.Name, AliasKinds.Person, first + " " + last, MatchMode.FullName);
                yield return new ScopeEntry(entity, Fields.Name + ":reversed", AliasKinds.Person, last + " " + first, MatchMode.FullName);
            }
            if (!string.IsNullOrEmpty(last) && !last.Contains(' ') && last.Length >= 4 && !IsCommonWord(TurkishFold.Fold(last)))
                yield return new ScopeEntry(entity, Fields.Name + ":surname", AliasKinds.Person, last, MatchMode.Surname);
        }
    }
}
