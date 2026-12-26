using System;
using System.Text;
using NUnit.Framework;

namespace SimplyLocalize.Tests
{
    public class LanguagePackFileTests
    {
        private const string ProjectId = "f15f912ed02e4649ad97f602443d5900";
        private const string SetId = "17d6323f920b45be9467982834dd7442";
        private const string EntryId = "7eb156a38b22449bbca4aa225ba75b36";
        private const string Header = "{\"schemaVersion\":1,\"projectId\":\"" + ProjectId + "\",\"packId\":\"fr-test_1\","
            + "\"language\":\"fr_CA\",\"mode\":\"override\",\"sets\":[";
        private const string Prefix = Header + "{\"setId\":\"" + SetId + "\",\"entries\":[";
        private const string Entry = "{\"entryId\":\"" + EntryId + "\",\"value\":\"Jouer\"}";
        private const string End = "]}]}";
        private const string Valid = Prefix + Entry + End;

        [Test] public void AcceptsBomEscapesAndUnorderedFieldsWithoutKeepingTranslatorMetadata()
        {
            string json = "\uFEFF \n" + Valid.Replace("\"override\"", "\"add\", \"fallback\":\"EN_us\", \"displayName\":\"Français\"")
                .Replace(Entry, "{\"value\":\"Привет \\uD83C\\uDF0D\\n\\r\\b\\t\\f\\/\\\\\\\"\","
                    + "\"note\":\"Optional\",\"original\":\"Play\",\"key\":\"Menu/Old\",\"entryId\":\"" + EntryId + "\"}");
            var file = LanguagePackFile.Parse(json);
            Assert.AreEqual(ProjectId, file.ProjectId);
            Assert.AreEqual("fr-test_1", file.PackId);
            Assert.AreEqual("fr-CA", file.Language);
            Assert.AreEqual("Français", file.DisplayName);
            Assert.AreEqual("en-US", file.Fallback);
            Assert.IsTrue(file.IsAddition);
            Assert.AreEqual("Привет 🌍\n\r\b\t\f/\\\"", file.Sets[SetId][EntryId]);
        }

        [Test] public void OverridesSupportEmptyTemplatesAndOptionalNames()
        {
            var file = LanguagePackFile.Parse(Valid.Replace("Jouer", ""));
            Assert.IsFalse(file.IsAddition);
            Assert.AreEqual("", file.Fallback);
            Assert.AreEqual("", file.DisplayName);
            Assert.AreEqual("", file.Sets[SetId][EntryId]);
            Assert.IsEmpty(LanguagePackFile.Parse(Header + "],\"fallback\":\"\",\"displayName\":\"\"}").Sets);
            Assert.IsEmpty(LanguagePackFile.Parse(Prefix + End).Sets[SetId]);
        }

        [TestCase("\"schemaVersion\":1,", "")]
        [TestCase("\"schemaVersion\":1", "\"schemaVersion\":1.0")]
        [TestCase("\"schemaVersion\":1", "\"schemaVersion\":1e0")]
        [TestCase("\"schemaVersion\":1", "\"schemaVersion\":\"1\"")]
        [TestCase("\"schemaVersion\":1", "\"schemaVersion\":2")]
        [TestCase("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1")]
        [TestCase("\"mode\":\"override\",", "")]
        [TestCase("\"override\"", "\"add\"")]
        [TestCase("\"override\"", "\"add\",\"displayName\":\" \",\"fallback\":\"en\"")]
        [TestCase("\"override\"", "\"add\",\"displayName\":\"French\"")]
        [TestCase("\"override\"", "\"override\",\"displayName\":\"a\\nb\"")]
        [TestCase("\"override\"", "\"unknown\"")]
        [TestCase("\"override\"", "\"override\",\"fallback\":\"not a language\"")]
        [TestCase("fr_CA", "fr/../../bad")]
        [TestCase("fr-test_1", "../mod")]
        [TestCase("fr-test_1", "-mod")]
        [TestCase("fr-test_1", "möd")]
        [TestCase("fr-test_1", "")]
        [TestCase(ProjectId, "00000000000000000000000000000000")]
        [TestCase(SetId, "not-a-guid")]
        [TestCase(EntryId, SetId)]
        [TestCase(EntryId, "7EB156A38B22449BBCA4AA225BA75B36")]
        [TestCase("\"sets\"", "\"file\"")]
        [TestCase("\"entries\"", "\"entries\":[],\"entries\"")]
        [TestCase("\"entries\"", "\"file\":\"extra.json\",\"entries\"")]
        [TestCase("\"value\"", "\"key\"")]
        [TestCase("\"value\"", "\"value\":\"x\",\"\\u0076alue\"")]
        [TestCase("\"value\"", "\"original\":5,\"value\"")]
        [TestCase("\"value\"", "\"key\":true,\"value\"")]
        [TestCase("\"value\"", "\"note\":null,\"value\"")]
        [TestCase("\"value\"", "\"unknown\":\"field\",\"value\"")]
        [TestCase("\"Jouer\"", "null")]
        [TestCase("\"Jouer\"", "true")]
        [TestCase("\"Jouer\"", "[]")]
        [TestCase("\"Jouer\"", "'Jouer'")]
        [TestCase("\"Jouer\"", "\"Jouer\",")]
        [TestCase("Jouer", "\\z")]
        [TestCase("Jouer", "\\uFFFF\\uD800")]
        [TestCase("Jouer", "\\uD800\\u0001")]
        [TestCase("Jouer", "\\uDC00")]
        [TestCase("Jouer", "\\u03xz")]
        [TestCase("Jouer", "Raw\nnewline")]
        [TestCase("{\"schemaVersion\"", "{/* comment */\"schemaVersion\"")]
        [TestCase("{\"schemaVersion\"", "{\u00a0\"schemaVersion\"")]
        [TestCase(End, ",]}]}")]
        [TestCase(End, "]}]}{}")]
        public void RejectsInvalidSchemaAndJson(string original, string replacement)
        {
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(Valid.Replace(original, replacement)));
        }

        [Test] public void RejectsRepeatedIdsInAnyOrderAcrossSets()
        {
            string set = Prefix.Substring(Header.Length) + Entry + "]}";
            string other = set.Replace(SetId, "ea71bb65e8884be78706ddbfad4a2019");
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(Header + set + "," + other + "]}"));
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(Header + set + "," + set + "]}"));
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(Prefix + Entry + "," + Entry + End));
        }

        [Test] public void BoundsUtf8BytesStringsNestingAndErrorMessages()
        {
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(null));
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(""));
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(Valid.Replace("Jouer", "\uD800")));
            var mixed = Valid.Replace("Jouer", "あ");
            var full = mixed.PadRight(LanguagePackFile.MaxBytes - 2);
            Assert.AreEqual("あ", LanguagePackFile.Parse(full).Sets[SetId][EntryId]);
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(full + " "));
            var tooLong = new string('x', LanguagePackFile.MaxStringLength + 1);
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(Valid.Replace("Jouer", tooLong)));
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(Valid.Replace("fr-test_1", new string('a', 65))));
            var error = Assert.Throws<FormatException>(() => LanguagePackFile.Parse(Valid.Replace("value", tooLong)));
            Assert.Less(error.Message.Length, 160);
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(Prefix + new string('[', 50000)));
        }

        [Test] public void CapsSetsAndTotalEntriesAcrossSets()
        {
            var sets = new StringBuilder(Header);
            for (int i = 1; i <= LanguagePackFile.MaxSets + 1; i++)
                sets.Append(i == 1 ? "" : ",").Append("{\"setId\":\"").Append(i.ToString("x32")).Append("\",\"entries\":[]}");
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(sets + "]}"));

            var rows = new StringBuilder(Prefix);
            for (int i = 1; i <= LanguagePackFile.MaxEntries; i++)
                rows.Append(i == 1 ? "" : ",").Append("{\"entryId\":\"").Append(i.ToString("x32")).Append("\",\"value\":\"\"}");
            Assert.AreEqual(LanguagePackFile.MaxEntries, LanguagePackFile.Parse(rows + End).Sets[SetId].Count);
            rows.Append("]},{\"setId\":\"ea71bb65e8884be78706ddbfad4a2019\",\"entries\":[").Append(Entry).Append(End);
            Assert.Less(rows.Length, LanguagePackFile.MaxBytes);
            Assert.Throws<FormatException>(() => LanguagePackFile.Parse(rows.ToString()));
        }
    }
}
