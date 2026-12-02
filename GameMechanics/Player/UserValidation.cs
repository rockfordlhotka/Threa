using Csla;
using System;
using Threa.Dal;
using System.Threading.Tasks;
using System.Security.Claims;
using System.Collections.Generic;

namespace GameMechanics.Player;

[Serializable]
public class UserValidation : CommandBase<UserValidation>
{
    public static readonly PropertyInfo<ClaimsPrincipal> PrincipalProperty = RegisterProperty<ClaimsPrincipal>(nameof(Principal));
    public ClaimsPrincipal Principal
    {
        get => ReadProperty(PrincipalProperty);
        set => LoadProperty(PrincipalProperty, value);
    }

    [Execute]
    private async Task Execute(string username, string password, [Inject] IPlayerDal dal, [Inject] IUnitOfWork unitOfWork)
    {
        // Credentials are required here, not only in the DAL: a missing password must never
        // turn into "look the user up without checking"
        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
            throw new System.Security.SecurityException("Invalid credentials");

        // Wrong passwords lock the account's sign-in for a while (PasswordAttempts). A locked
        // account is answered like any wrong password, after the same password check, so neither
        // the answer nor its timing tells whether the username exists or is locked.
        var account = await dal.GetPlayerByEmailAsync(username);
        Threa.Dal.Dto.Player player;
        try
        {
            player = await dal.GetPlayerByEmailAsync(username, password);
        }
        catch (NotFoundException)
        {
            // A locked account isn't counted further (the lockout isn't extended by more guesses).
            // The other cases do the same transaction (taking the write lock, reading the record),
            // so the time a failure takes doesn't tell whether the username exists either.
            if (account != null && !PasswordAttempts.IsLockedOut(account))
                await PasswordAttempts.RecordFailureAsync(dal, unitOfWork, account.Id);
            else
                await unitOfWork.RunAsync(async () => { _ = await dal.GetPlayerByEmailAsync(username); });
            throw;
        }
        if (PasswordAttempts.IsLockedOut(player))
            throw new NotFoundException($"{nameof(Threa.Dal.Dto.Player)} {username}");
        if (player.FailedPasswordAttempts > 0 || player.PasswordLockoutUntil != null)
            await PasswordAttempts.RecordSuccessAsync(dal, unitOfWork, player.Id);
        if (!player.IsEnabled)
            throw new InvalidOperationException("Account is disabled");
        Principal = GetPrincipal(player);
    }

    private ClaimsPrincipal GetPrincipal(Threa.Dal.Dto.Player user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, user.Email),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.GivenName, user.Name),
            new(ClaimTypes.Email, user.Email)
        };
        if (!string.IsNullOrEmpty(user.Roles))
        {
            foreach (var role in user.Roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                claims.Add(new Claim(ClaimTypes.Role, role));
            }
        }
        var identity = new ClaimsIdentity(claims, "password");
        return new ClaimsPrincipal(identity);
    }
}
