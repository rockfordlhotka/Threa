using Csla;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Threading.Tasks;
using Threa.Dal;

namespace GameMechanics.Test;

/// <summary>
/// The player business objects save through IPlayerDal.SavePlayerAsync, which replaces
/// the whole stored record. These tests check that each save keeps the fields the
/// object doesn't expose (password hash, roles, recovery data...).
/// </summary>
[TestClass]
public class PlayerSaveTests : TestBase
{
    private const string OriginalPassword = "original-pw";

    private async Task<Threa.Dal.Dto.Player> AddFullPlayerAsync(string email = "bob", string roles = "Player,Administrator")
    {
        var salt = BCrypt.Net.BCrypt.GenerateSalt(4);
        return await AddPlayerAsync(new Threa.Dal.Dto.Player
        {
            Id = 0,
            Email = email,
            Name = "Bob",
            Salt = salt,
            HashedPassword = BCrypt.Net.BCrypt.HashPassword(OriginalPassword, salt),
            Roles = roles,
            IsEnabled = true,
            SecretQuestion = "Pet?",
            SecretAnswer = "fluffy",
            ContactEmail = "bob@example.com",
            UseGravatar = false,
            FailedRecoveryAttempts = 2,
            RecoveryLockoutUntil = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ImageUrl = "avatar.png"
        });
    }

    private static async Task WaitWhileBusyAsync(Csla.Core.ITrackStatus obj)
    {
        for (int i = 0; i < 100 && obj.IsBusy; i++)
            await Task.Delay(50);
    }

    [TestMethod]
    public async Task PlayerPasswordSave_NewPassword_StoresBCryptHashAndKeepsOtherFields()
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync();
        var portal = provider.GetRequiredService<IDataPortal<PlayerPassword>>();

        var pw = await portal.FetchAsync(saved.Id);
        pw.OldPassword = OriginalPassword;
        pw.NewPassword = "new-secret-1";
        _ = await pw.SaveAsync();

        var dal = provider.GetRequiredService<IPlayerDal>();
        var stored = await dal.GetPlayerAsync(saved.Id);
        Assert.IsNotNull(stored);
        Assert.AreNotEqual("new-secret-1", stored.HashedPassword, "Password must not be stored in plaintext");
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify("new-secret-1", stored.HashedPassword));
        Assert.AreEqual("Player,Administrator", stored.Roles);
        Assert.AreEqual("Pet?", stored.SecretQuestion);
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify("fluffy", stored.SecretAnswer)); // stored hashed
        Assert.AreEqual("bob@example.com", stored.ContactEmail);
        Assert.AreEqual(2, stored.FailedRecoveryAttempts);
        Assert.IsNotNull(stored.RecoveryLockoutUntil);

        // The user can log in with the new password
        var login = await dal.GetPlayerByEmailAsync("bob", "new-secret-1");
        Assert.AreEqual(saved.Id, login.Id);
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("wrong-pw")]
    public async Task PlayerPasswordSave_WrongOldPassword_RefusedAndHashUnchanged(string oldPassword)
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync();
        var portal = provider.GetRequiredService<IDataPortal<PlayerPassword>>();

        var pw = await portal.FetchAsync(saved.Id);
        pw.OldPassword = oldPassword;
        pw.NewPassword = "new-secret-1";
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => pw.SaveAsync());

        StringAssert.Contains(ex.BusinessExceptionMessage, "current password is incorrect");
        var stored = await provider.GetRequiredService<IPlayerDal>().GetPlayerAsync(saved.Id);
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify(OriginalPassword, stored!.HashedPassword), "The password must not change");
    }

    [DataTestMethod]
    [DataRow("bob", "wrong-pw")]
    [DataRow("nobody", OriginalPassword)]
    public async Task Login_WithoutTheRightPassword_Refused(string username, string password)
    {
        var provider = InitServices(seedData: false);
        await AddFullPlayerAsync();
        var portal = provider.GetRequiredService<IDataPortal<UserValidation>>();

        var ex = await Assert.ThrowsAsync<DataPortalException>(() => portal.ExecuteAsync(username, password));
        Assert.IsInstanceOfType<NotFoundException>(ex.BusinessException);
    }

    [DataTestMethod]
    [DataRow("bob", "")]
    [DataRow("bob", null)]
    [DataRow("", OriginalPassword)]
    [DataRow(null, OriginalPassword)]
    public async Task Login_MissingUsernameOrPassword_RefusedBeforeTheLookup(string? username, string? password)
    {
        // UserValidation refuses these itself, whatever the DAL would do
        var provider = InitServices(seedData: false);
        await AddFullPlayerAsync();
        var portal = provider.GetRequiredService<IDataPortal<UserValidation>>();

        var ex = await Assert.ThrowsAsync<DataPortalException>(() => portal.ExecuteAsync(username, password));
        Assert.IsInstanceOfType<System.Security.SecurityException>(ex.BusinessException);
    }

    [TestMethod]
    public async Task Login_RightPassword_SignsIn()
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync();

        var login = await provider.GetRequiredService<IDataPortal<UserValidation>>().ExecuteAsync("bob", OriginalPassword);

        Assert.IsTrue(login.Principal.Identity!.IsAuthenticated);
        Assert.AreEqual(saved.Id.ToString(), login.Principal.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
    }

    [TestMethod]
    public async Task GetPlayerByEmailWithPassword_EmptyPassword_NotFound()
    {
        // The password overload is the login check: an empty password must never skip verification
        var provider = InitServices(seedData: false);
        await AddFullPlayerAsync();

        await Assert.ThrowsAsync<NotFoundException>(() =>
            provider.GetRequiredService<IPlayerDal>().GetPlayerByEmailAsync("bob", ""));
    }

    [TestMethod]
    public async Task PlayerEditSave_ChangeName_KeepsPasswordRolesAndEnabledState()
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync();
        var dal = provider.GetRequiredService<IPlayerDal>();
        var disabled = await dal.GetPlayerAsync(saved.Id);
        disabled!.IsEnabled = false;
        await dal.SavePlayerAsync(disabled);

        var portal = provider.GetRequiredService<IDataPortal<PlayerEdit>>();
        var edit = await portal.FetchAsync(saved.Id);
        edit.Name = "Robert";
        await WaitWhileBusyAsync(edit);
        _ = await edit.SaveAsync();

        var stored = await dal.GetPlayerAsync(saved.Id);
        Assert.IsNotNull(stored);
        Assert.AreEqual("Robert", stored.Name);
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify(OriginalPassword, stored.HashedPassword), "Password hash must survive a profile save");
        Assert.AreEqual("Player,Administrator", stored.Roles);
        Assert.IsFalse(stored.IsEnabled, "A disabled user must stay disabled");
        Assert.AreEqual(2, stored.FailedRecoveryAttempts);
    }

    [TestMethod]
    public async Task PlayerEditSave_MixedCaseSecretAnswer_StoredTrimmedLowercaseAndValidates()
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync(roles: "Player");
        var portal = provider.GetRequiredService<IDataPortal<PlayerEdit>>();

        var edit = await portal.FetchAsync(saved.Id);
        edit.SecretAnswer = "  Mister Whiskers ";
        edit.CurrentPassword = OriginalPassword;
        await WaitWhileBusyAsync(edit);
        _ = await edit.SaveAsync();

        var dal = provider.GetRequiredService<IPlayerDal>();
        var stored = await dal.GetPlayerAsync(saved.Id);
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify("mister whiskers", stored!.SecretAnswer)); // stored hashed

        // Clear the seeded lockout so the answer can be checked
        stored.RecoveryLockoutUntil = null;
        stored.FailedRecoveryAttempts = 0;
        await dal.SavePlayerAsync(stored);
        Assert.IsTrue(await GameMechanics.Player.RecoveryAttempts.CheckAnswerAsync(dal, Services!.GetRequiredService<IUnitOfWork>(), "bob", "Mister Whiskers"));
    }

    [TestMethod]
    public async Task PlayerEditFetch_NeverLoadsTheStoredSecretAnswer()
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync(roles: "Player");

        var edit = await provider.GetRequiredService<IDataPortal<PlayerEdit>>().FetchAsync(saved.Id);

        Assert.AreEqual(string.Empty, edit.SecretAnswer, "The answer would be sent to the browser");
        Assert.AreEqual("Pet?", edit.SecretQuestion);
    }

    [DataTestMethod]
    [DataRow("", "new answer", null)]
    [DataRow("wrong-pw", "new answer", null)]
    [DataRow("", "new answer", "New question?")]
    public async Task PlayerEditSave_RecoveryChangeWithoutCurrentPassword_RefusedAndUnchanged(
        string currentPassword, string newAnswer, string? newQuestion)
    {
        // A session left signed in must not be able to set the answer and then reset the password with it
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync(roles: "Player");
        var edit = await provider.GetRequiredService<IDataPortal<PlayerEdit>>().FetchAsync(saved.Id);

        edit.CurrentPassword = currentPassword;
        edit.SecretAnswer = newAnswer;
        if (newQuestion != null)
            edit.SecretQuestion = newQuestion;
        await WaitWhileBusyAsync(edit);
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => edit.SaveAsync());

        StringAssert.Contains(ex.BusinessExceptionMessage, "current password");
        var stored = await provider.GetRequiredService<IPlayerDal>().GetPlayerAsync(saved.Id);
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify("fluffy", stored!.SecretAnswer)); // stored hashed
        Assert.AreEqual("Pet?", stored.SecretQuestion);
    }

    [TestMethod]
    public async Task PlayerEditSave_NewQuestionWithoutAnswer_Refused()
    {
        // The old answer would be kept for a different question, and recovery would then fail
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync(roles: "Player");
        var edit = await provider.GetRequiredService<IDataPortal<PlayerEdit>>().FetchAsync(saved.Id);

        edit.SecretQuestion = "First car?";
        edit.CurrentPassword = OriginalPassword;
        await WaitWhileBusyAsync(edit);
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => edit.SaveAsync());

        StringAssert.Contains(ex.BusinessExceptionMessage, "answer to the new secret question");
        var stored = await provider.GetRequiredService<IPlayerDal>().GetPlayerAsync(saved.Id);
        Assert.AreEqual("Pet?", stored!.SecretQuestion);
    }

    [TestMethod]
    public async Task PlayerEditSave_BlankAnswerNoPassword_ProfileSavedAnswerKept()
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync(roles: "Player");
        var edit = await provider.GetRequiredService<IDataPortal<PlayerEdit>>().FetchAsync(saved.Id);

        edit.Name = "Robert";
        await WaitWhileBusyAsync(edit);
        _ = await edit.SaveAsync();

        var stored = await provider.GetRequiredService<IPlayerDal>().GetPlayerAsync(saved.Id);
        Assert.AreEqual("Robert", stored!.Name);
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify("fluffy", stored.SecretAnswer), "A blank answer keeps the stored one"); // stored hashed
    }

    [TestMethod]
    public async Task AdminUserEditUpdate_ToggleGameMaster_KeepsRecoveryAndContactData()
    {
        var provider = InitServices(seedData: false);
        // A second admin so the last-admin rule doesn't interfere
        await AddFullPlayerAsync(email: "otheradmin", roles: "Administrator");
        var saved = await AddFullPlayerAsync(roles: "Player");
        var portal = provider.GetRequiredService<IDataPortal<AdminUserEdit>>();

        var user = await portal.FetchAsync(saved.Id);
        user.IsGameMaster = true;
        await WaitWhileBusyAsync(user);
        _ = await user.SaveAsync();

        var dal = provider.GetRequiredService<IPlayerDal>();
        var stored = await dal.GetPlayerAsync(saved.Id);
        Assert.IsNotNull(stored);
        StringAssert.Contains(stored.Roles, Roles.GameMaster);
        Assert.AreEqual("Pet?", stored.SecretQuestion);
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify("fluffy", stored.SecretAnswer)); // stored hashed
        Assert.AreEqual("bob@example.com", stored.ContactEmail);
        Assert.IsFalse(stored.UseGravatar);
        Assert.AreEqual("avatar.png", stored.ImageUrl);
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify(OriginalPassword, stored.HashedPassword));
    }

    [TestMethod]
    public async Task GetPlayerByEmail_DifferentCase_FindsPlayer()
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync(email: "Bob");
        var dal = provider.GetRequiredService<IPlayerDal>();

        var found = await dal.GetPlayerByEmailAsync("bob");
        Assert.AreEqual(saved.Id, found?.Id);
        var login = await dal.GetPlayerByEmailAsync("BOB", OriginalPassword);
        Assert.AreEqual(saved.Id, login.Id);
    }

    [TestMethod]
    public async Task UserRegistrationInsert_UsernameDiffersOnlyByCase_ThrowsDuplicate()
    {
        var provider = InitServices(seedData: false);
        await AddFullPlayerAsync(email: "Bob");
        var portal = provider.GetRequiredService<IDataPortal<UserRegistration>>();

        var registration = portal.Create();
        registration.Username = "bob";
        registration.Password = "password123";
        registration.SecretQuestion = "Q?";
        registration.SecretAnswer = "A";

        var ex = await Assert.ThrowsExactlyAsync<DataPortalException>(() => registration.SaveAsync());
        Assert.IsInstanceOfType<DuplicateKeyException>(ex.BusinessException);
    }

    [TestMethod]
    [DataRow("administrator", Roles.Administrator)]
    [DataRow("GAMEMASTER", Roles.GameMaster)]
    [DataRow(" Player ", Roles.Player)]
    [DataRow("superuser", null)]
    [DataRow(null, null)]
    public void Canonical_AnyCasing_ReturnsCanonicalRole(string? input, string? expected)
    {
        Assert.AreEqual(expected, Roles.Canonical(input));
    }

    // The player's own map colours (design/NPC_DISPOSITION.md "The map"): five #rrggbb colours,
    // empty on the object (null stored) for the default colour

    private static async Task<PlayerEdit> FetchEditAsync(IDataPortal<PlayerEdit> portal, int id)
    {
        var edit = await portal.FetchAsync(id);
        await WaitWhileBusyAsync(edit);
        return edit;
    }

    [TestMethod]
    public async Task PlayerEditSave_MapColors_Set_StoresThemAndFetchesBack()
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync(roles: "Player");
        var portal = provider.GetRequiredService<IDataPortal<PlayerEdit>>();

        var edit = await FetchEditAsync(portal, saved.Id);
        edit.MapColorPc = "#112233";
        edit.MapColorMine = "#445566";
        edit.MapColorHostile = "#d55e00";
        edit.MapColorNeutral = "#b8b8b8";
        edit.MapColorFriendly = "#009e73";
        await WaitWhileBusyAsync(edit);
        _ = await edit.SaveAsync();

        var stored = await provider.GetRequiredService<IPlayerDal>().GetPlayerAsync(saved.Id);
        Assert.IsNotNull(stored!.MapColors);
        Assert.AreEqual("#112233", stored.MapColors!.PlayerCharacter);
        Assert.AreEqual("#445566", stored.MapColors.Mine);
        Assert.AreEqual("#d55e00", stored.MapColors.Hostile);
        Assert.AreEqual("#b8b8b8", stored.MapColors.Neutral);
        Assert.AreEqual("#009e73", stored.MapColors.Friendly);

        var reread = await FetchEditAsync(portal, saved.Id);
        Assert.AreEqual("#112233", reread.MapColorPc);
        Assert.AreEqual("#445566", reread.MapColorMine);
        Assert.AreEqual("#d55e00", reread.MapColorHostile);
        Assert.AreEqual("#b8b8b8", reread.MapColorNeutral);
        Assert.AreEqual("#009e73", reread.MapColorFriendly);
    }

    [TestMethod]
    public async Task PlayerEditSave_MapColorsUnset_StoresNothingAndEmptyIsTheDefault()
    {
        // An existing row has no MapColors: the edit loads it as five empty strings (the defaults)
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync(roles: "Player");
        var dal = provider.GetRequiredService<IPlayerDal>();
        Assert.IsNull((await dal.GetPlayerAsync(saved.Id))!.MapColors);
        var portal = provider.GetRequiredService<IDataPortal<PlayerEdit>>();

        var edit = await FetchEditAsync(portal, saved.Id);
        Assert.AreEqual(string.Empty, edit.MapColorPc);
        Assert.AreEqual(string.Empty, edit.MapColorMine);
        Assert.AreEqual(string.Empty, edit.MapColorHostile);
        Assert.AreEqual(string.Empty, edit.MapColorNeutral);
        Assert.AreEqual(string.Empty, edit.MapColorFriendly);

        // One colour set: it alone is stored, the rest stay null (the defaults)
        edit.MapColorHostile = "#d55e00";
        await WaitWhileBusyAsync(edit);
        _ = await edit.SaveAsync();
        var stored = await dal.GetPlayerAsync(saved.Id);
        Assert.AreEqual("#d55e00", stored!.MapColors?.Hostile);
        Assert.IsNull(stored.MapColors!.PlayerCharacter);
        Assert.IsNull(stored.MapColors.Mine);
        Assert.IsNull(stored.MapColors.Neutral);
        Assert.IsNull(stored.MapColors.Friendly);

        // Cleared again: empty is stored as null, and with none set there is no MapColors at all
        edit.MapColorHostile = string.Empty;
        await WaitWhileBusyAsync(edit);
        _ = await edit.SaveAsync();
        stored = await dal.GetPlayerAsync(saved.Id);
        Assert.IsNull(stored!.MapColors, "Empty colours are stored as null (the defaults)");
    }

    [DataTestMethod]
    [DataRow("red")]
    [DataRow("#12345")]
    [DataRow("#gggggg")]
    [DataRow("d55e00")]
    public async Task PlayerEditFetch_MapColourNotHex_RuleFails(string colour)
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync(roles: "Player");
        var portal = provider.GetRequiredService<IDataPortal<PlayerEdit>>();

        var edit = await FetchEditAsync(portal, saved.Id);
        Assert.IsTrue(edit.IsValid);
        edit.MapColorHostile = colour;
        Assert.IsFalse(edit.IsValid, $"\"{colour}\" is not a map colour");
        Assert.IsFalse(edit.IsSavable);

        // The other four are still fine, and a valid hex passes the rule again
        edit.MapColorHostile = "#009e73";
        Assert.IsTrue(edit.IsValid);
    }

    [TestMethod]
    public async Task PlayerMapColorsInfo_Fetch_ReturnsThePlayersColours()
    {
        var provider = InitServices(seedData: false);
        var saved = await AddFullPlayerAsync(roles: "Player");
        var editPortal = provider.GetRequiredService<IDataPortal<PlayerEdit>>();
        var infoPortal = provider.GetRequiredService<IDataPortal<PlayerMapColorsInfo>>();

        // The saved colours, for the map canvas (the caller's own view)
        var edit = await FetchEditAsync(editPortal, saved.Id);
        edit.MapColorPc = "#112233";
        edit.MapColorMine = "#445566";
        edit.MapColorHostile = "#d55e00";
        edit.MapColorNeutral = "#b8b8b8";
        edit.MapColorFriendly = "#009e73";
        await WaitWhileBusyAsync(edit);
        _ = await edit.SaveAsync();

        var info = await infoPortal.FetchAsync(saved.Id);
        Assert.AreEqual("#112233", info.PlayerCharacter);
        Assert.AreEqual("#445566", info.Mine);
        Assert.AreEqual("#d55e00", info.Hostile);
        Assert.AreEqual("#b8b8b8", info.Neutral);
        Assert.AreEqual("#009e73", info.Friendly);

        // Unset: null (the default colours)
        var other = await AddFullPlayerAsync(email: "other", roles: "Player");
        var none = await infoPortal.FetchAsync(other.Id);
        Assert.IsNull(none.PlayerCharacter);
        Assert.IsNull(none.Mine);
        Assert.IsNull(none.Hostile);
        Assert.IsNull(none.Neutral);
        Assert.IsNull(none.Friendly);
    }
}
