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
}
