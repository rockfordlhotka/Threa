using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Csla;
using Csla.Configuration;
using GameMechanics.Player;
using Microsoft.Extensions.DependencyInjection;
using Threa.Dal;

namespace GameMechanics.Test;

[TestClass]
[DoNotParallelize]
public class PasswordRecoveryTests : TestBase
{

    private async Task<int> CreateTestUser(IDataPortal<UserRegistration> registrationPortal, string username = "testuser", string secretAnswer = "test answer")
    {
        // Create a test user with known credentials
        var registration = await registrationPortal.CreateAsync();
        registration.Username = username;
        registration.Password = "password123";
        registration.SecretQuestion = "What is your test question?";
        registration.SecretAnswer = secretAnswer;
        registration = await registration.SaveAsync();
        return registration.Id;
    }

    [TestMethod]
    public async Task GetSecretQuestion_ExistingUser_ReturnsQuestion()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();

        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser");

        // Act
        var cmd = await portal.CreateAsync();
        cmd.Username = "testuser";
        cmd = await portal.ExecuteAsync(cmd);

        // Assert
        Assert.AreEqual("What is your test question?", cmd.SecretQuestion);
        Assert.IsFalse(cmd.IsLockedOut);
        Assert.AreEqual(3, cmd.RemainingAttempts);
    }

    [TestMethod]
    public async Task GetSecretQuestion_UnknownUser_ReturnsEmptyQuestion()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();

        await ClearPlayersAsync();

        // Act - no user created
        var cmd = await portal.CreateAsync();
        cmd.Username = "unknownuser";
        cmd = await portal.ExecuteAsync(cmd);

        // Assert - empty question but no error (prevent enumeration)
        Assert.AreEqual(string.Empty, cmd.SecretQuestion);
        Assert.IsFalse(cmd.IsLockedOut);
    }

    [TestMethod]
    public async Task ValidateAnswer_CorrectAnswer_ReturnsValid()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();

        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser", "my secret");

        // Act
        var cmd = await portal.CreateAsync();
        cmd.Username = "testuser";
        cmd.SecretAnswer = "My Secret"; // Different case, extra spaces ok via trim
        cmd = await portal.ExecuteAsync(cmd);

        // Assert
        Assert.IsTrue(cmd.IsAnswerValid);
        Assert.IsFalse(cmd.IsLockedOut);
    }

    [TestMethod]
    public async Task ValidateAnswer_WrongAnswer_ReturnsInvalid()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();

        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser", "correct answer");

        // Act
        var cmd = await portal.CreateAsync();
        cmd.Username = "testuser";
        cmd.SecretAnswer = "wrong answer";
        cmd = await portal.ExecuteAsync(cmd);

        // Assert
        Assert.IsFalse(cmd.IsAnswerValid);
        Assert.AreEqual(2, cmd.RemainingAttempts);
        Assert.IsFalse(cmd.IsLockedOut);
    }

    [TestMethod]
    public async Task ValidateAnswer_ThreeWrongAttempts_LocksOut()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();

        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser", "correct answer");

        // Act - 3 wrong attempts
        for (int i = 0; i < 3; i++)
        {
            var cmd = await portal.CreateAsync();
            cmd.Username = "testuser";
            cmd.SecretAnswer = "wrong answer";
            cmd = await portal.ExecuteAsync(cmd);
        }

        // Assert - next attempt should show locked out
        var checkCmd = await portal.CreateAsync();
        checkCmd.Username = "testuser";
        checkCmd = await portal.ExecuteAsync(checkCmd);

        Assert.IsTrue(checkCmd.IsLockedOut);
        Assert.IsTrue(checkCmd.ErrorMessage.Contains("Too many failed attempts"));
    }

    /// <summary>Step 2 with the right answer: the reset token it returns.</summary>
    private static async Task<string> TokenAsync(IDataPortal<PasswordRecovery> portal, string username = "testuser", string answer = "secret")
    {
        var cmd = await portal.CreateAsync();
        cmd.Username = username;
        cmd.SecretAnswer = answer;
        cmd = await portal.ExecuteAsync(cmd);
        Assert.IsTrue(cmd.IsAnswerValid);
        Assert.IsFalse(string.IsNullOrEmpty(cmd.ResetToken), "A right answer returns a reset token");
        return cmd.ResetToken;
    }

    /// <summary>Step 3: a new password with a reset token.</summary>
    private static async Task<PasswordRecovery> ResetAsync(IDataPortal<PasswordRecovery> portal, string token, string newPassword, string username = "testuser")
    {
        var cmd = await portal.CreateAsync();
        cmd.Username = username;
        cmd.ResetToken = token;
        cmd.NewPassword = newPassword;
        return await portal.ExecuteAsync(cmd);
    }

    private async Task<IDataPortal<PasswordRecovery>> SetupUserAsync(IServiceProvider provider, string username = "testuser", string answer = "secret")
    {
        await ClearPlayersAsync();
        await CreateTestUser(provider.GetRequiredService<IDataPortal<UserRegistration>>(), username, answer);
        return provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
    }

    [TestMethod]
    public async Task ResetPassword_WithTheTokenFromARightAnswer_Succeeds()
    {
        var provider = InitServices();
        var portal = await SetupUserAsync(provider);

        var cmd = await ResetAsync(portal, await TokenAsync(portal), "newpassword123");

        Assert.IsTrue(cmd.PasswordResetSuccess);
        Assert.AreEqual(string.Empty, cmd.ErrorMessage);
        var login = await provider.GetRequiredService<IPlayerDal>().GetPlayerByEmailAsync("testuser", "newpassword123");
        Assert.IsNotNull(login);
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task ResetPassword_WithoutAValidToken_RefusedEvenWithTheRightAnswer(string token)
    {
        // Step 3 can be executed on its own (it's a data portal command): the answer alone,
        // or a made-up token, doesn't reset the password
        var provider = InitServices();
        var portal = await SetupUserAsync(provider);
        await TokenAsync(portal); // a real token exists, but isn't the one offered

        var cmd = await portal.CreateAsync();
        cmd.Username = "testuser";
        cmd.SecretAnswer = "secret";
        cmd.ResetToken = token;
        cmd.NewPassword = "hijacked123";
        cmd = await portal.ExecuteAsync(cmd);

        Assert.IsFalse(cmd.PasswordResetSuccess);
        Assert.IsFalse(cmd.IsTokenValid);
        var dal = provider.GetRequiredService<IPlayerDal>();
        await Assert.ThrowsAsync<Exception>(() => dal.GetPlayerByEmailAsync("testuser", "hijacked123"),
            "The new password must not work");
    }

    [TestMethod]
    public async Task ResetPassword_TokenUsedTwice_SecondRefused()
    {
        var provider = InitServices();
        var portal = await SetupUserAsync(provider);
        var token = await TokenAsync(portal);

        Assert.IsTrue((await ResetAsync(portal, token, "newpassword123")).PasswordResetSuccess);
        var again = await ResetAsync(portal, token, "hijacked123");

        Assert.IsFalse(again.PasswordResetSuccess);
        Assert.IsFalse(again.IsTokenValid);
        Assert.IsNotNull(await provider.GetRequiredService<IPlayerDal>().GetPlayerByEmailAsync("testuser", "newpassword123"));
    }

    [TestMethod]
    public async Task ResetPassword_ExpiredToken_Refused()
    {
        var provider = InitServices();
        var portal = await SetupUserAsync(provider);
        var token = await TokenAsync(portal);
        var dal = provider.GetRequiredService<IPlayerDal>();
        var player = await dal.GetPlayerByEmailAsync("testuser");
        player!.ResetTokenExpiresUtc = DateTime.UtcNow.AddSeconds(-1);
        await dal.SavePlayerAsync(player);

        var cmd = await ResetAsync(portal, token, "newpassword123");

        Assert.IsFalse(cmd.PasswordResetSuccess);
        Assert.IsFalse(cmd.IsTokenValid);
    }

    [TestMethod]
    public async Task ResetPassword_ShortPasswordWithAnExpiredToken_BackToTheAnswerStep()
    {
        var provider = InitServices();
        var portal = await SetupUserAsync(provider);
        var token = await TokenAsync(portal);
        var dal = provider.GetRequiredService<IPlayerDal>();
        var player = await dal.GetPlayerByEmailAsync("testuser");
        player!.ResetTokenExpiresUtc = DateTime.UtcNow.AddSeconds(-1);
        await dal.SavePlayerAsync(player);

        var cmd = await ResetAsync(portal, token, "short");

        Assert.IsFalse(cmd.IsTokenValid);
        StringAssert.Contains(cmd.ErrorMessage, "expired");
    }

    [TestMethod]
    public async Task ResetPassword_AnotherAccountsToken_Refused()
    {
        var provider = InitServices();
        var portal = await SetupUserAsync(provider);
        await CreateTestUser(provider.GetRequiredService<IDataPortal<UserRegistration>>(), "victim", "other");
        await TokenAsync(portal, "victim", "other");
        var mine = await TokenAsync(portal);

        var cmd = await ResetAsync(portal, mine, "hijacked123", username: "victim");

        Assert.IsFalse(cmd.PasswordResetSuccess);
        await Assert.ThrowsAsync<Exception>(() => provider.GetRequiredService<IPlayerDal>().GetPlayerByEmailAsync("victim", "hijacked123"));
    }

    [TestMethod]
    public async Task ResetToken_NotStoredInTheClear()
    {
        var provider = InitServices();
        var portal = await SetupUserAsync(provider);

        var token = await TokenAsync(portal);

        var stored = await provider.GetRequiredService<IPlayerDal>().GetPlayerByEmailAsync("testuser");
        Assert.IsNotNull(stored!.ResetTokenHash);
        Assert.AreNotEqual(token, stored.ResetTokenHash);
    }

    [TestMethod]
    public async Task ValidateAnswer_ParallelWrongGuesses_StillLockOut()
    {
        // Each guess reads and rewrites the attempt counter; in parallel they used to overwrite
        // each other and the lockout never tripped
        var provider = InitServices();
        var portal = await SetupUserAsync(provider);

        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
        {
            var guess = await portal.CreateAsync();
            guess.Username = "testuser";
            guess.SecretAnswer = $"guess {i}";
            await portal.ExecuteAsync(guess);
        })));

        Assert.IsTrue(RecoveryAttempts.IsLockedOut(await provider.GetRequiredService<IPlayerDal>().GetPlayerByEmailAsync("testuser")));
    }

    [TestMethod]
    public async Task ResetPassword_ShortPassword_RefusedAndTheTokenStillWorks()
    {
        var provider = InitServices();
        var portal = await SetupUserAsync(provider);
        var token = await TokenAsync(portal);

        var shortOne = await ResetAsync(portal, token, "short");
        var fixedOne = await ResetAsync(portal, token, "newpassword123");

        Assert.IsFalse(shortOne.PasswordResetSuccess);
        Assert.IsTrue(shortOne.IsTokenValid, "The page stays on the new-password step");
        StringAssert.Contains(shortOne.ErrorMessage, "at least 6 characters");
        Assert.IsTrue(fixedOne.PasswordResetSuccess);
    }

    [TestMethod]
    public async Task ResetPassword_LockedOutAfterTheToken_Refused()
    {
        var provider = InitServices();
        var portal = await SetupUserAsync(provider);
        var token = await TokenAsync(portal);

        for (int i = 0; i < 3; i++)
        {
            var wrong = await portal.CreateAsync();
            wrong.Username = "testuser";
            wrong.SecretAnswer = "guess";
            await portal.ExecuteAsync(wrong);
        }
        var cmd = await ResetAsync(portal, token, "newpassword123");

        Assert.IsTrue(cmd.IsLockedOut);
        Assert.IsFalse(cmd.PasswordResetSuccess);
    }

    [TestMethod]
    public async Task ValidateAnswer_CaseInsensitive_Succeeds()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();

        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser", "My Secret Answer");

        // Act - provide different case with extra spaces
        var cmd = await portal.CreateAsync();
        cmd.Username = "testuser";
        cmd.SecretAnswer = "  MY SECRET ANSWER  ";
        cmd = await portal.ExecuteAsync(cmd);

        // Assert
        Assert.IsTrue(cmd.IsAnswerValid);
    }
}
