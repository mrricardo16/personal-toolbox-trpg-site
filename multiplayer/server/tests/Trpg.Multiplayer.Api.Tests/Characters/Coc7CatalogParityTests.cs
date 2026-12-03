using System.Text.Json;
using System.Text.RegularExpressions;
using Trpg.Multiplayer.Api.Characters;
using Xunit;

namespace Trpg.Multiplayer.Api.Tests.Characters;

public sealed class Coc7CatalogParityTests
{
    [Fact]
    public void Catalog_MatchesFrozenSinglePlayerLibraryJsonByteForByte()
    {
        var repoRoot = FindRepoRoot();
        var librarySource = File.ReadAllText(Path.Combine(repoRoot, "src", "scenarios", "library.js"));

        var spSkillsJson = ExtractConstJson(librarySource, "COC_SKILL_DEFINITIONS");
        var spOccupationsJson = ExtractConstJson(librarySource, "COC_OCCUPATIONS");

        using var skillsDoc = JsonDocument.Parse(spSkillsJson);
        var spSkills = skillsDoc.RootElement.EnumerateArray().ToArray();
        Assert.Equal(52, spSkills.Length);
        Assert.Equal(spSkills.Length, Coc7Catalog.Skills.Count);

        for (var index = 0; index < spSkills.Length; index++)
        {
            var expected = spSkills[index];
            var actual = Coc7Catalog.Skills[index];

            Assert.Equal(expected.GetProperty("id").GetString(), actual.Id);
            Assert.Equal(expected.GetProperty("name").GetString(), actual.Name);
            Assert.Equal(expected.GetProperty("category").GetString(), actual.Category);
            var expectedLocked = expected.TryGetProperty("locked", out var lockedElem) && lockedElem.GetBoolean();
            Assert.Equal(expectedLocked, actual.Locked);

            var baseElem = expected.GetProperty("base");
            if (baseElem.ValueKind == JsonValueKind.String)
            {
                var baseToken = baseElem.GetString();
                if (baseToken == "half_dex")
                {
                    Assert.Equal(Coc7SkillBaseKind.HalfDex, actual.BaseKind);
                }
                else if (baseToken == "edu")
                {
                    Assert.Equal(Coc7SkillBaseKind.Edu, actual.BaseKind);
                }
                else
                {
                    Assert.Fail($"Unexpected dynamic base token '{baseToken}' for skill '{actual.Id}'.");
                }
            }
            else
            {
                Assert.Equal(Coc7SkillBaseKind.Fixed, actual.BaseKind);
                Assert.Equal(baseElem.GetInt32(), actual.FixedBase);
            }
        }

        using var occupationsDoc = JsonDocument.Parse(spOccupationsJson);
        var spOccupations = occupationsDoc.RootElement.EnumerateArray().ToArray();
        Assert.Equal(11, spOccupations.Length);
        Assert.Equal(spOccupations.Length, Coc7Catalog.Occupations.Count);

        for (var index = 0; index < spOccupations.Length; index++)
        {
            var expected = spOccupations[index];
            var actual = Coc7Catalog.Occupations[index];

            Assert.Equal(expected.GetProperty("id").GetString(), actual.Id);
            Assert.Equal(expected.GetProperty("name").GetString(), actual.Name);
            var credit = expected.GetProperty("credit").EnumerateArray().ToArray();
            Assert.Equal(credit[0].GetInt32(), actual.CreditMin);
            Assert.Equal(credit[1].GetInt32(), actual.CreditMax);
            Assert.Equal(expected.GetProperty("freeSkills").GetInt32(), actual.FreeSkills);

            var expectedFixed = expected.GetProperty("fixedSkills").EnumerateArray().Select(e => e.GetString() ?? throw new InvalidDataException("Missing fixed skill ID")).ToArray();
            Assert.Equal(expectedFixed, actual.FixedSkills);

            var expectedFormulas = expected.GetProperty("formulas").EnumerateArray().ToArray();
            Assert.Equal(expectedFormulas.Length, actual.Formulas.Count);
            for (var fi = 0; fi < expectedFormulas.Length; fi++)
            {
                var ef = expectedFormulas[fi];
                var af = actual.Formulas[fi];
                Assert.Equal(ef.GetProperty("id").GetString(), af.Id);
                Assert.Equal(ef.GetProperty("label").GetString(), af.Label);
                var expectedTerms = ef.GetProperty("terms").EnumerateArray().ToArray();
                Assert.Equal(expectedTerms.Length, af.Terms.Count);
                for (var ti = 0; ti < expectedTerms.Length; ti++)
                {
                    var termParts = expectedTerms[ti].EnumerateArray().ToArray();
                    Assert.Equal(termParts[0].GetString(), af.Terms[ti].AttributeId);
                    Assert.Equal(termParts[1].GetInt32(), af.Terms[ti].Multiplier);
                }
            }

            var expectedGroups = expected.GetProperty("choiceGroups").EnumerateArray().ToArray();
            Assert.Equal(expectedGroups.Length, actual.ChoiceGroups.Count);
            for (var gi = 0; gi < expectedGroups.Length; gi++)
            {
                var eg = expectedGroups[gi];
                var ag = actual.ChoiceGroups[gi];
                Assert.Equal(eg.GetProperty("label").GetString(), ag.Label);
                Assert.Equal(eg.GetProperty("choose").GetInt32(), ag.Choose);
                var expectedGroupSkills = eg.GetProperty("skills").EnumerateArray().Select(e => e.GetString() ?? throw new InvalidDataException("Missing choice skill ID")).ToArray();
                Assert.Equal(expectedGroupSkills, ag.Skills);
            }
        }
    }

    [Fact]
    public void FormulasAndDerivedStats_MatchSinglePlayerCheckEngineSemantics()
    {
        var attrs = new Coc7Attributes(Str: 55, Con: 65, Siz: 60, Dex: 55, App: 45, Int: 70, Pow: 65, Edu: 75);

        var derived = Coc7Catalog.ComputeInitialDerived(attrs);
        Assert.Equal(12, derived.MaxHp); // floor((65 + 60) / 10) = 12
        Assert.Equal(12, derived.InitialHp);
        Assert.Equal(65, derived.InitialSan);
        Assert.Equal(99, derived.MaxSan);

        Assert.Equal(27, Coc7Catalog.GetSkillBase("dodge", attrs)); // floor(55 / 2) = 27
        Assert.Equal(75, Coc7Catalog.GetSkillBase("own_language", attrs));
        Assert.Equal(25, Coc7Catalog.GetSkillBase("spot_hidden", attrs));
        Assert.Equal(0, Coc7Catalog.GetSkillBase("cthulhu_mythos", attrs));
        Assert.Equal(0, Coc7Catalog.GetSkillBase("credit_rating", attrs));

        var explorer = Coc7Catalog.OccupationById["explorer"];
        Assert.Equal(240, Coc7Catalog.CalculateOccupationPoints(explorer.Formulas.Single(f => f.Id == "edu2app2"), attrs));
        Assert.Equal(260, Coc7Catalog.CalculateOccupationPoints(explorer.Formulas.Single(f => f.Id == "edu2dex2"), attrs));
        Assert.Equal(260, Coc7Catalog.CalculateOccupationPoints(explorer.Formulas.Single(f => f.Id == "edu2str2"), attrs));

        var professor = Coc7Catalog.OccupationById["professor"];
        Assert.Equal(300, Coc7Catalog.CalculateOccupationPoints(professor.Formulas.Single(f => f.Id == "edu4"), attrs));
        Assert.Equal(140, Coc7Catalog.CalculateInterestPoints(attrs));
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "scenarios", "library.js")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing src/scenarios/library.js.");
    }

    private static string ExtractConstJson(string source, string constName)
    {
        var pattern = $@"const\s+{Regex.Escape(constName)}\s*=\s*(\[[^\r\n]+\]);";
        var match = Regex.Match(source, pattern, RegexOptions.CultureInvariant);
        Assert.True(match.Success, $"Could not find {constName} in src/scenarios/library.js.");
        return match.Groups[1].Value;
    }
}
