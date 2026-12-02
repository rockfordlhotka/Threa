using System;
using System.Threading.Tasks;
using Csla;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Threa.Dal;

namespace GameMechanics.Test;

/// <summary>
/// Wrong-password lockout (PasswordAttempts): sign-in and the current-password checks pause an
/// account after five wrong passwords in a row.
/// </summary>
[TestClass]
public class PasswordLockoutTests : TestBase
{
    private const string Password = "right-pw";

    private async Task<Threa.Dal.Dto.Player> AddBobAsync()
    {
        var salt = BCrypt.Net.BCrypt.GenerateSalt(4);
        return await AddPlayerAsync(new Threa.Dal.Dto.Player
        {
            Id = 0, Email = "bob", Name = "Bob", Salt = salt,
            HashedPassword = BCrypt.Net.BCrypt.HashPassword(Password, salt),
            Roles = "Player", IsEnabled = true, SecretQuestion = "Pet?", SecretAnswer = "fluffy"
        });
    }

    private IPlayerDal Dal => Services!.GetRequiredService<IPlayerDal>();
    private IDataPortal<UserValidation> Login => Services!.GetRequiredService<IDataPortal<UserValidation>>();

    private async Task WrongLoginsAsync(int count)
    {
        for (int i = 0; i < count; i++)
            await Assert.ThrowsAsync<DataPortalException>(() => Login.ExecuteAsync("bob", "wrong"));
    }

    [TestMethod]
    public async Task Login_FiveWrongPasswords_RightPasswordRefusedWhileLocked()
    {
        InitServices(seedData: false);
        await AddBobAsync();

        await WrongLoginsAsync(PasswordAttempts.MaxFailures);

        var ex = await Assert.ThrowsAsync<DataPortalException>(() => Login.ExecuteAsync("bob", Password));
        Assert.IsInstanceOfType<NotFoundException>(ex.BusinessException, "Answered like any wrong password");
        var stored = await Dal.GetPlayerByEmailAsync("bob");
        Assert.IsTrue(PasswordAttempts.IsLockedOut(stored!));
    }

    [TestMethod]
    public async Task Login_WrongPasswordsDuringLockout_DontExtendIt()
    {
        InitServices(seedData: false);
        await AddBobAsync();
        await WrongLoginsAsync(PasswordAttempts.MaxFailures);
        var lockedUntil = (await Dal.GetPlayerByEmailAsync("bob"))!.PasswordLockoutUntil;

        await WrongLoginsAsync(3);

        var stored = await Dal.GetPlayerByEmailAsync("bob");
        Assert.AreEqual(lockedUntil, stored!.PasswordLockoutUntil);
        Assert.AreEqual(PasswordAttempts.MaxFailures, stored.FailedPasswordAttempts);
    }

    [TestMethod]
    public async Task Login_FourWrongThenRight_SignsInAndClearsTheCount()
    {
        InitServices(seedData: false);
        await AddBobAsync();

        await WrongLoginsAsync(PasswordAttempts.MaxFailures - 1);
        var login = await Login.ExecuteAsync("bob", Password);

        Assert.IsTrue(login.Principal.Identity!.IsAuthenticated);
        var stored = await Dal.GetPlayerByEmailAsync("bob");
        Assert.AreEqual(0, stored!.FailedPasswordAttempts);
        Assert.IsNull(stored.PasswordLockoutUntil);
    }

    [TestMethod]
    public async Task Login_LockoutRunOut_RightPasswordSignsIn()
    {
        InitServices(seedData: false);
        var bob = await AddBobAsync();
        await WrongLoginsAsync(PasswordAttempts.MaxFailures);
        var stored = await Dal.GetPlayerAsync(bob.Id);
        stored!.PasswordLockoutUntil = DateTime.UtcNow.AddMinutes(-1);
        await Dal.SavePlayerAsync(stored);

        var login = await Login.ExecuteAsync("bob", Password);

        Assert.IsTrue(login.Principal.Identity!.IsAuthenticated);
    }

    [TestMethod]
    public async Task ResetPassword_DuringLockout_NewPasswordWorks()
    {
        InitServices(seedData: false);
        await AddBobAsync();
        await WrongLoginsAsync(PasswordAttempts.MaxFailures);

        await Dal.ResetPasswordAsync("bob", "brand-new-pw");
        var login = await Login.ExecuteAsync("bob", "brand-new-pw");

        Assert.IsTrue(login.Principal.Identity!.IsAuthenticated);
    }

    [TestMethod]
    public async Task ChangePassword_FiveWrongCurrentPasswords_LockedAndSignInLockedToo()
    {
        InitServices(seedData: false);
        var bob = await AddBobAsync();
        SignIn(bob.Id, Roles.Player);
        var portal = Services!.GetRequiredService<IDataPortal<PlayerPassword>>();

        for (int i = 0; i < PasswordAttempts.MaxFailures; i++)
        {
            var wrong = await portal.FetchAsync(bob.Id);
            wrong.OldPassword = "wrong";
            wrong.NewPassword = "taken-over";
            await Assert.ThrowsAsync<DataPortalException>(() => wrong.SaveAsync());
        }
        var right = await portal.FetchAsync(bob.Id);
        right.OldPassword = Password;
        right.NewPassword = "taken-over";
        var ex = await Assert.ThrowsAsync<DataPortalException>(() => right.SaveAsync());

        Assert.AreEqual(PasswordAttempts.LockedOutMessage, ex.BusinessExceptionMessage);
        var stored = await Dal.GetPlayerAsync(bob.Id);
        Assert.IsTrue(BCrypt.Net.BCrypt.Verify(Password, stored!.HashedPassword), "The password must not change");
        await Assert.ThrowsAsync<DataPortalException>(() => Login.ExecuteAsync("bob", Password));
    }

    [TestMethod]
    public async Task ChangePassword_RightCurrentPassword_ClearsTheCount()
    {
        InitServices(seedData: false);
        var bob = await AddBobAsync();
        await WrongLoginsAsync(2);
        SignIn(bob.Id, Roles.Player);
        var portal = Services!.GetRequiredService<IDataPortal<PlayerPassword>>();

        var change = await portal.FetchAsync(bob.Id);
        change.OldPassword = Password;
        change.NewPassword = "new-pw-1";
        _ = await change.SaveAsync();

        var stored = await Dal.GetPlayerAsync(bob.Id);
        Assert.AreEqual(0, stored!.FailedPasswordAttempts);
    }

    [TestMethod]
    public async Task ChangeSecretAnswer_WrongCurrentPasswords_CountTowardTheLockout()
    {
        InitServices(seedData: false);
        var bob = await AddBobAsync();
        SignIn(bob.Id, Roles.Player);
        var portal = Services!.GetRequiredService<IDataPortal<PlayerEdit>>();

        for (int i = 0; i < PasswordAttempts.MaxFailures; i++)
        {
            var edit = await portal.FetchAsync(bob.Id);
            edit.SecretAnswer = "rex";
            edit.CurrentPassword = "wrong";
            await Assert.ThrowsAsync<DataPortalException>(() => edit.SaveAsync());
        }

        var stored = await Dal.GetPlayerAsync(bob.Id);
        Assert.IsTrue(PasswordAttempts.IsLockedOut(stored!));
    }
}
