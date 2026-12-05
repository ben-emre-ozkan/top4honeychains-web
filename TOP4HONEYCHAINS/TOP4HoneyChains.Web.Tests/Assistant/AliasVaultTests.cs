using TOP4HoneyChains.Web.Services.Assistant.Privacy;
using Xunit;

namespace TOP4HoneyChains.Web.Tests.Assistant
{
    // Brief section 5: out, in, back and the last gate. All values here are invented for the tests.
    public class AliasVaultTests
    {
        private static readonly EntityRef Bee1 = new(EntityTypes.Beekeeper, "bk-1");
        private static readonly EntityRef Bee2 = new(EntityTypes.Beekeeper, "bk-2");
        private static readonly EntityRef Bee3 = new(EntityTypes.Beekeeper, "bk-3");
        private static readonly EntityRef Member = new(EntityTypes.Member, "user-1");

        private static ScopeDirectory Scope(params string[] visible)
        {
            var entries = new List<ScopeEntry>();
            entries.AddRange(ScopeDirectoryBuilder.BeekeeperEntries("bk-1", "İsmail", "Yazıcı", "+905321234567", "TR-BEE-TEST-000101", new[] { "TR061234567890" }));
            entries.AddRange(ScopeDirectoryBuilder.BeekeeperEntries("bk-2", "Ayşe", "Çelikkol", null, "TR-BEE-TEST-000102", Array.Empty<string>()));
            entries.AddRange(ScopeDirectoryBuilder.BeekeeperEntries("bk-3", "Mehmet", "Çelikkol", null, "TR-BEE-TEST-000103", Array.Empty<string>()));
            entries.Add(new ScopeEntry(Member, Fields.UserName, AliasKinds.Person, "zz_test_operator", MatchMode.Token));
            entries.Add(new ScopeEntry(Member, Fields.Email, AliasKinds.Email, "zz.test.operator@example.invalid", MatchMode.Token));
            return new ScopeDirectory(entries, visible.Length == 0 ? new[] { EntityTypes.Beekeeper, EntityTypes.Member } : visible);
        }

        [Fact]
        public void Out_gives_one_stable_alias_per_entity_and_field()
        {
            var vault = new AliasVault(Scope());
            var a = vault.Alias(Bee1, Fields.Name, AliasKinds.Person);
            Assert.Equal("⟦P1⟧", a);
            Assert.Equal(a, vault.Alias(Bee1, Fields.Name + ":reversed", AliasKinds.Person));
            Assert.Equal("⟦P2⟧", vault.Alias(Bee2, Fields.Name, AliasKinds.Person));
            Assert.Equal("⟦N1⟧", vault.Alias(Bee1, Fields.BusinessNumber, AliasKinds.Number));
            Assert.Equal(3, vault.Added.Count);
        }

        [Fact]
        public void Stored_aliases_continue_their_numbering()
        {
            var vault = new AliasVault(Scope(), new[] { new AliasEntry("⟦P4⟧", AliasKinds.Person, Bee2, Fields.Name) });
            Assert.Equal("⟦P4⟧", vault.Alias(Bee2, Fields.Name, AliasKinds.Person));
            Assert.Equal("⟦P5⟧", vault.Alias(Bee1, Fields.Name, AliasKinds.Person));
        }

        [Theory]
        [InlineData("İsmail Yazıcı teslimat yaptı mı?")]
        [InlineData("ISMAIL YAZICI teslimat yaptı mı?")]
        [InlineData("ismail yazici teslimat yaptı mı?")]
        [InlineData("Yazıcı İsmail teslimat yaptı mı?")]
        public void In_replaces_full_names_turkish_aware(string text)
        {
            var vault = new AliasVault(Scope());
            var result = vault.AliasIncoming(text);
            Assert.StartsWith("⟦P1⟧ teslimat", result);
            Assert.Equal(Bee1, vault.Resolve("⟦P1⟧"));
        }

        [Fact]
        public void In_keeps_an_apostrophe_suffix_and_needs_a_capital_for_a_surname_alone()
        {
            var vault = new AliasVault(Scope());
            Assert.Equal("⟦P1⟧'nın lotu nerede?", vault.AliasIncoming("Yazıcı'nın lotu nerede?"));
            Assert.Equal("⟦P1⟧’nın lotu", vault.AliasIncoming("Yazıcı’nın lotu"));
            // lower case: an ordinary word (yazıcı = printer), left alone
            Assert.Equal("yazıcı bozuldu", vault.AliasIncoming("yazıcı bozuldu"));
        }

        [Fact]
        public void A_surname_of_two_people_is_hidden_without_naming_either()
        {
            var vault = new AliasVault(Scope());
            var result = vault.AliasIncoming("Çelikkol bugün geldi");
            Assert.DoesNotContain("Çelikkol", result);
            var alias = AliasVault.AliasesIn(result).Single();
            Assert.Null(vault.Resolve(alias));
            Assert.Equal("Çelikkol", vault.Reveal(alias));
            // the full name still names one person
            Assert.Equal(Bee2, vault.Resolve(AliasVault.AliasesIn(vault.AliasIncoming("Ayşe Çelikkol")).Single()));
        }

        [Theory]
        [InlineData("0532 123 45 67")]
        [InlineData("+90 (532) 123-45-67")]
        [InlineData("05321234567")]
        public void In_replaces_known_phones_in_any_format(string phone)
        {
            var vault = new AliasVault(Scope());
            var result = vault.AliasIncoming($"Bu numarayı ara: {phone}.");
            Assert.Equal("Bu numarayı ara: ⟦T1⟧.", result);
            Assert.Equal(Bee1, vault.Resolve("⟦T1⟧"));
        }

        [Fact]
        public void Detectors_hide_numbers_mails_and_identity_numbers_the_platform_does_not_know()
        {
            var vault = new AliasVault(Scope());
            var result = vault.AliasIncoming("TR-BEE-TEST-000999, TR341234567890, yeni@example.invalid, 0533 765 43 21, 12345678901 ve C-ABCDEF");
            Assert.DoesNotContain("000999", result);
            Assert.DoesNotContain("TR341234567890", result);
            Assert.DoesNotContain("yeni@example.invalid", result);
            Assert.DoesNotContain("765 43 21", result);
            Assert.DoesNotContain("12345678901", result);
            Assert.DoesNotContain("C-ABCDEF", result);
            // typed values: no entity, so a tool can never act on them; the value is shown back to the user from memory
            foreach (var alias in AliasVault.AliasesIn(result))
                Assert.Null(vault.Resolve(alias));
            Assert.Contains(AliasVault.AliasesIn(result), a => vault.Reveal(a) == "yeni@example.invalid");
            Assert.All(vault.Added, a => Assert.Equal(EntityTypes.Typed, a.Entity.Type));
        }

        [Fact]
        public void Known_numbers_and_member_values_map_to_their_entity()
        {
            var vault = new AliasVault(Scope());
            var result = vault.AliasIncoming("TR-BEE-TEST-000101 ve TR061234567890 ile zz.test.operator@example.invalid ve zz_test_operator");
            var aliases = AliasVault.AliasesIn(result).ToList();
            Assert.Equal(4, aliases.Count);
            Assert.Equal(Bee1, vault.Resolve(aliases[0]));
            Assert.Equal(Bee1, vault.Resolve(aliases[1]));
            Assert.Equal(Member, vault.Resolve(aliases[2]));
            Assert.Equal(Member, vault.Resolve(aliases[3]));
        }

        [Fact]
        public void Organization_names_honey_types_and_amounts_stay_as_they_are()
        {
            var vault = new AliasVault(Scope());
            const string text = "Lot #12: 17,5 kg çiçek balı, Test Kooperatifi, 2026-12-01";
            Assert.Equal(text, vault.AliasIncoming(text));
        }

        [Fact]
        public void Back_reveals_only_what_the_role_may_read()
        {
            var vault = new AliasVault(Scope(EntityTypes.Member));
            var bee = vault.Alias(Bee1, Fields.Name, AliasKinds.Person);
            var member = vault.Alias(Member, Fields.UserName, AliasKinds.Person);
            Assert.Null(vault.Reveal(bee));   // beekeepers not readable for this role: a neutral chip
            Assert.Equal("zz_test_operator", vault.Reveal(member));
            Assert.Null(vault.Reveal("⟦P99⟧"));
        }

        [Fact]
        public void Resolve_refuses_entities_outside_the_scope_and_links()
        {
            var outside = new EntityRef(EntityTypes.Beekeeper, "bk-other");
            var vault = new AliasVault(Scope(), new[] { new AliasEntry("⟦P1⟧", AliasKinds.Person, outside, Fields.Name) });
            Assert.Null(vault.Resolve("⟦P1⟧"));
            Assert.Null(vault.Resolve(vault.Link("lot:12")));
        }

        // ---------------------------------------------------------------- last gate

        [Theory]
        [InlineData("{\"text\":\"İsmail Yazıcı\"}", 'P')]
        [InlineData("{\"text\":\"ISMAIL  YAZICI\"}", 'P')]
        [InlineData("{\"text\":\"Yazıcı, İsmail\"}", 'P')]
        [InlineData("{\"text\":\"call 0532-123-45-67\"}", 'T')]
        [InlineData("{\"text\":\"+905321234567\"}", 'T')]
        [InlineData("{\"text\":\"tr-bee-test-000101\"}", 'N')]
        [InlineData("{\"text\":\"TR061234567890\"}", 'N')]
        [InlineData("{\"text\":\"zz.test.operator@example.invalid\"}", 'E')]
        public void Last_gate_blocks_a_body_with_a_known_real_value(string body, char kind)
        {
            var vault = new AliasVault(Scope());
            var e = Assert.Throws<LastGateException>(() => vault.Check(body));
            Assert.Contains(e.Hits, h => h.Kind == kind);
            // the incident carries the kind and the field, never the value
            Assert.All(e.Hits, h => Assert.DoesNotContain("Yazıcı", h.Field));
        }

        [Fact]
        public void Last_gate_passes_aliases_and_a_surname_alone()
        {
            var vault = new AliasVault(Scope());
            var body = "{\"text\":\"" + vault.AliasIncoming("İsmail Yazıcı ve 0532 123 45 67, TR-BEE-TEST-000101") + "\",\"note\":\"the printer (yazıcı) is broken\"}";
            vault.Check(body);
            Assert.Empty(vault.Scan(body));
        }

        [Fact]
        public void Last_gate_also_knows_typed_values()
        {
            var vault = new AliasVault(Scope());
            var aliased = vault.AliasIncoming("yeni@example.invalid");
            vault.Check(aliased);
            Assert.Throws<LastGateException>(() => vault.Check("{\"a\":\"yeni@example.invalid\"}"));
        }

        [Fact]
        public void Last_gate_knows_people_a_tool_added_to_the_scope()
        {
            var scope = Scope();
            var vault = new AliasVault(scope);
            scope.Add(ScopeDirectoryBuilder.BeekeeperEntries("bk-9", "Zeynep", "Karabulutoğlu", null, "TR-BEE-TEST-000109", Array.Empty<string>()));
            Assert.Throws<LastGateException>(() => vault.Check("Zeynep Karabulutoğlu"));
            Assert.Throws<LastGateException>(() => vault.Check("TR-BEE-TEST-000109"));
        }
    }
}
