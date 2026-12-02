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

    [TestMethod]
    public async Task ResetPassword_ValidPassword_Succeeds()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();

        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser", "secret");

        // Act
        var cmd = await portal.CreateAsync();
        cmd.Username = "testuser";
        cmd.SecretAnswer = "secret";
        cmd.NewPassword = "newpassword123";
        cmd = await portal.ExecuteAsync(cmd);

        // Assert
        Assert.IsTrue(cmd.PasswordResetSuccess);
        Assert.AreEqual(string.Empty, cmd.ErrorMessage);
        var login = await provider.GetRequiredService<IPlayerDal>().GetPlayerByEmailAsync("testuser", "newpassword123");
        Assert.IsNotNull(login);
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("wrong answer")]
    public async Task ResetPassword_WithoutTheRightAnswer_RefusedAndPasswordUnchanged(string answer)
    {
        // Step 3 can be executed on its own (it's a data portal command), so it must check the answer itself
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();
        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser", "secret");

        var cmd = await portal.CreateAsync();
        cmd.Username = "testuser";
        cmd.SecretAnswer = answer;
        cmd.NewPassword = "hijacked123";
        cmd = await portal.ExecuteAsync(cmd);

        Assert.IsFalse(cmd.PasswordResetSuccess);
        Assert.IsFalse(cmd.IsAnswerValid);
        var dal = provider.GetRequiredService<IPlayerDal>();
        await Assert.ThrowsAsync<Exception>(() => dal.GetPlayerByEmailAsync("testuser", "hijacked123"),
            "The new password must not work");
    }

    [TestMethod]
    public async Task ValidateAnswer_ParallelWrongGuesses_StillLockOut()
    {
        // Each guess reads and rewrites the attempt counter; in parallel they used to overwrite
        // each other and the lockout never tripped
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();
        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser", "secret");

        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
        {
            var guess = await portal.CreateAsync();
            guess.Username = "testuser";
            guess.SecretAnswer = $"guess {i}";
            await portal.ExecuteAsync(guess);
        })));

        Assert.IsTrue(await provider.GetRequiredService<IPlayerDal>().IsRecoveryLockedOutAsync("testuser"));
    }

    [TestMethod]
    public async Task ResetPassword_RightAnswerShortPassword_AnswerAcceptedPasswordRefused()
    {
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();
        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser", "secret");

        var cmd = await portal.CreateAsync();
        cmd.Username = "testuser";
        cmd.SecretAnswer = "secret";
        cmd.NewPassword = "short";
        cmd = await portal.ExecuteAsync(cmd);

        Assert.IsTrue(cmd.IsAnswerValid, "The page stays on the new-password step");
        Assert.IsFalse(cmd.PasswordResetSuccess);
        StringAssert.Contains(cmd.ErrorMessage, "at least 6 characters");
    }

    [TestMethod]
    public async Task ResetPassword_WrongAnswers_LockOutEvenTheRightAnswer()
    {
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();
        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser", "secret");

        for (int i = 0; i < 3; i++)
        {
            var wrong = await portal.CreateAsync();
            wrong.Username = "testuser";
            wrong.SecretAnswer = "guess";
            wrong.NewPassword = "hijacked123";
            await portal.ExecuteAsync(wrong);
        }

        var cmd = await portal.CreateAsync();
        cmd.Username = "testuser";
        cmd.SecretAnswer = "secret";
        cmd.NewPassword = "newpassword123";
        cmd = await portal.ExecuteAsync(cmd);

        Assert.IsTrue(cmd.IsLockedOut);
        Assert.IsFalse(cmd.PasswordResetSuccess);
    }

    [TestMethod]
    public async Task ResetPassword_ShortPassword_Fails()
    {
        // Arrange
        var provider = InitServices();
        var portal = provider.GetRequiredService<IDataPortal<PasswordRecovery>>();
        var registrationPortal = provider.GetRequiredService<IDataPortal<UserRegistration>>();

        await ClearPlayersAsync();
        await CreateTestUser(registrationPortal, "testuser", "secret");

        // Act
        var cmd = await portal.CreateAsync();
        cmd.Username = "testuser";
        cmd.SecretAnswer = "secret";
        cmd.NewPassword = "short"; // Less than 6 chars
        cmd = await portal.ExecuteAsync(cmd);

        // Assert
        Assert.IsFalse(cmd.PasswordResetSuccess);
        Assert.IsTrue(cmd.ErrorMessage.Contains("at least 6 characters"));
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
