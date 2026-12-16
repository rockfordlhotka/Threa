using System.Threading.Tasks;
using Csla;
using GameMechanics.Powers;
using GameMechanics.Skills;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Test;

/// <summary>
/// design/POWERS.md "Built (stage 7)": the place delivery's settings on <see cref="PowerSettingsEdit"/> and their
/// rules (a place lasts a while; a duration gives its seconds, at least 1 and at most a year), and the DTO
/// round-trip of a place's when, seconds, terrain and darkness.
/// </summary>
[TestClass]
public class PowerPlaceSettingsTests : TestBase
{
    protected override void ConfigureAdditionalServices(IServiceCollection services)
    {
        services.AddGameMechanics();
    }

    private IDataPortal<SkillDefinitionEdit> Skills => Services!.GetRequiredService<IDataPortal<SkillDefinitionEdit>>();

    private async Task<SkillDefinitionEdit> NewSpellAsync(string id)
    {
        InitServices(seedData: false);
        var skill = await Skills.CreateAsync();
        skill.Id = id;
        skill.Name = "Wall of Fire";
        skill.PrimaryAttribute = "INT";
        skill.Category = SkillCategory.Spell;
        return skill;
    }

    private static string Broken(Csla.Core.BusinessBase target) => target.BrokenRulesCollection.ToString();

    // === The place's rules ===

    [TestMethod]
    public async Task Rules_PlaceThatDoesntLast_Refused()
    {
        var skill = await NewSpellAsync("place-rules");
        var power = skill.Power;
        power.Delivery = PowerDeliveryKind.Place;
        power.Range = 3;
        power.AreaMeters = 4;

        // An instant place is refused: a moment's blast is an area (stage 6), as is a toggle
        power.Lasting = PowerLastingKind.Instant;
        StringAssert.Contains(Broken(power), "A place lasts a while: give it a duration or sustain it.");
        Assert.IsFalse(power.IsValid, "an instant place is no place");

        power.Lasting = PowerLastingKind.Toggle;
        StringAssert.Contains(Broken(power), "A place lasts a while: give it a duration or sustain it.");
        Assert.IsFalse(power.IsValid, "a toggle place is no place");

        // A sustained place needs no seconds: it lasts while the concentration holds
        power.Lasting = PowerLastingKind.Sustained;
        Assert.IsTrue(power.IsValid, Broken(power));
    }

    [TestMethod]
    public async Task Rules_DurationPlaceNeedsItsSeconds()
    {
        var skill = await NewSpellAsync("place-seconds");
        var power = skill.Power;
        power.Delivery = PowerDeliveryKind.Place;
        power.Range = 3;
        power.AreaMeters = 4;
        power.Lasting = PowerLastingKind.Duration;

        StringAssert.Contains(Broken(power), "How long the place lasts: at least 1 second.");
        Assert.IsFalse(power.IsValid, "a duration place with no seconds");

        power.PlaceSeconds = 0;
        StringAssert.Contains(Broken(power), "How long the place lasts: at least 1 second.");

        power.PlaceSeconds = 60;
        Assert.IsTrue(power.IsValid, Broken(power));

        // A year, in seconds, is a place at most; longer is a ritual
        power.PlaceSeconds = GameRules.MaxPlaceSeconds;
        Assert.IsTrue(power.IsValid, Broken(power));
        power.PlaceSeconds = GameRules.MaxPlaceSeconds + 1;
        StringAssert.Contains(Broken(power), "A place lasts at most a year: longer is a ritual.");
        Assert.IsFalse(power.IsValid, "a place of more than a year is a ritual");
    }

    [TestMethod]
    public async Task Rules_PlaceRuleOnlyForAPlace()
    {
        var skill = await NewSpellAsync("place-only");
        var power = skill.Power;

        // The place's rules are the place's: an area that doesn't last is no business of the place rule
        power.Delivery = PowerDeliveryKind.Area;
        power.Range = 3;
        power.AreaMeters = 4;
        power.Lasting = PowerLastingKind.Instant;
        Assert.IsTrue(power.IsValid, Broken(power));

        power.Delivery = PowerDeliveryKind.Place;
        StringAssert.Contains(Broken(power), "A place lasts a while: give it a duration or sustain it.");
    }

    // === The DTO round-trip ===

    [TestMethod]
    public async Task Save_Place_KeepsTheFourSettings()
    {
        var skill = await NewSpellAsync("place-round-trip");
        var power = skill.Power;
        power.Delivery = PowerDeliveryKind.Place;
        power.Range = 3;
        power.AreaMeters = 4;
        power.AreaShape = PowerAreaShape.Line;
        power.Lasting = PowerLastingKind.Duration;
        power.PlaceWhen = PowerPlaceWhen.EndsRoundInside;
        power.PlaceSeconds = 30;
        power.PlaceTerrain = MapTerrain.Difficult;
        power.PlaceDarkness = true;
        Assert.IsTrue(skill.IsSavable, Broken(skill) + Broken(power));

        skill = await skill.SaveAsync();

        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("place-round-trip");
        Assert.AreEqual(PowerPlaceWhen.EndsRoundInside, stored!.Power!.Delivery.PlaceWhen);
        Assert.AreEqual(30, stored.Power.Delivery.PlaceSeconds);
        Assert.AreEqual(MapTerrain.Difficult, stored.Power.Delivery.PlaceTerrain);
        Assert.IsTrue(stored.Power.Delivery.PlaceDarkness);
        Assert.AreEqual(PowerAreaShape.Line, stored.Power.Delivery.AreaShape, "a place keeps its shape as an area does");
        var loaded = await Skills.FetchAsync("place-round-trip");
        Assert.AreEqual(PowerPlaceWhen.EndsRoundInside, loaded.Power.PlaceWhen);
        Assert.AreEqual(30, loaded.Power.PlaceSeconds);
        Assert.AreEqual(MapTerrain.Difficult, loaded.Power.PlaceTerrain);
        Assert.IsTrue(loaded.Power.PlaceDarkness);
    }

    [TestMethod]
    public async Task Save_PlaceSwitchedToAnArea_DropsThePlaceFields()
    {
        var skill = await NewSpellAsync("place-drop");
        skill.Power.Delivery = PowerDeliveryKind.Place;
        skill.Power.Range = 3;
        skill.Power.AreaMeters = 4;
        skill.Power.Lasting = PowerLastingKind.Sustained;
        skill.Power.PlaceWhen = PowerPlaceWhen.Enters;
        skill.Power.PlaceSeconds = 30;
        skill.Power.PlaceTerrain = MapTerrain.Difficult;
        skill.Power.PlaceDarkness = true;
        Assert.IsTrue(skill.IsSavable, Broken(skill) + Broken(skill.Power));
        skill = await skill.SaveAsync();

        skill.Power.Delivery = PowerDeliveryKind.Area;
        skill = await skill.SaveAsync();

        var stored = await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("place-drop");
        Assert.AreEqual(PowerDeliveryKind.Area, stored!.Power!.Delivery.Kind);
        Assert.AreEqual(PowerPlaceWhen.EntersOrEndsRound, stored.Power.Delivery.PlaceWhen);
        Assert.IsNull(stored.Power.Delivery.PlaceSeconds);
        Assert.AreEqual(MapTerrain.Normal, stored.Power.Delivery.PlaceTerrain);
        Assert.IsFalse(stored.Power.Delivery.PlaceDarkness);
    }

    // === Visible (Rocky 2026-12-16: players see only areas with something visible in them; decision 80) ===

    [TestMethod]
    public async Task Save_Visible_OnByDefaultAndKept()
    {
        var skill = await NewSpellAsync("visible-save");
        skill.Power.Delivery = PowerDeliveryKind.Place;
        skill.Power.Range = 3;
        skill.Power.AreaMeters = 4;
        skill.Power.Lasting = PowerLastingKind.Sustained;
        Assert.IsTrue(skill.Power.Visible, "on by default: the GM turns it off for a silence");

        skill.Power.Visible = false;
        skill = await skill.SaveAsync();

        Assert.IsFalse((await Services!.GetRequiredService<ISkillDal>().GetSkillAsync("visible-save"))!.Power!.Outcome.Visible);
        Assert.IsFalse((await Skills.FetchAsync("visible-save")).Power.Visible);
    }

    [TestMethod]
    public void Deserialize_PowerStoredBeforeVisible_IsVisible()
    {
        var power = System.Text.Json.JsonSerializer.Deserialize<PowerOutcome>("{\"DamageType\":null}")!;

        Assert.IsTrue(power.Visible);
    }

    [TestMethod]
    [DataRow(true, false, true, DisplayName = "set visible")]
    [DataRow(false, false, false, DisplayName = "set not visible (a silence)")]
    [DataRow(false, true, true, DisplayName = "darkness always")]
    public void IsVisible_Settings_MatchesTheRule(bool visible, bool darkness, bool expected)
    {
        var power = new PowerSettings
        {
            Delivery = new PowerDelivery { Kind = PowerDeliveryKind.Place, PlaceDarkness = darkness },
            Outcome = new PowerOutcome { Visible = visible }
        };

        Assert.AreEqual(expected, PowerCasting.IsVisible(power));
    }
}