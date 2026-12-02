using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Csla;
using Threa.Dal;

namespace GameMechanics.Player
{
    [Serializable]
    public class PlayerPassword : BusinessBase<PlayerPassword>
    {
        /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
        [Csla.ObjectAuthorizationRules]
        public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
        {
            Csla.Rules.BusinessRules.AddRule(typeof(PlayerPassword), new GameMechanics.Security.IsCallerRule(Csla.Rules.AuthorizationActions.GetObject, 0));
            Csla.Rules.BusinessRules.AddRule(typeof(PlayerPassword), new GameMechanics.Security.IsCallerRule(Csla.Rules.AuthorizationActions.EditObject, IdProperty));
        }

        public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
        public int Id
        {
            get => GetProperty(IdProperty);
            private set => LoadProperty(IdProperty, value);
        }

        public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
        public string Name
        {
            get => GetProperty(NameProperty);
            private set => LoadProperty(NameProperty, value);
        }

        public static readonly PropertyInfo<string> EmailProperty = RegisterProperty<string>(nameof(Email));
        public string Email
        {
            get => GetProperty(EmailProperty);
            private set => LoadProperty(EmailProperty, value);
        }

        public static readonly PropertyInfo<string> OldPasswordProperty = RegisterProperty<string>(nameof(OldPassword));
        public string OldPassword
        {
            get => GetProperty(OldPasswordProperty);
            set => SetProperty(OldPasswordProperty, value);
        }

        public static readonly PropertyInfo<string> NewPasswordProperty = RegisterProperty<string>(nameof(NewPassword));
        [Required]
        public string NewPassword
        {
            get => GetProperty(NewPasswordProperty);
            set => SetProperty(NewPasswordProperty, value);
        }

        public static readonly PropertyInfo<string> ImageUrlProperty = RegisterProperty<string>(nameof(ImageUrl));
        public string ImageUrl
        {
            get => GetProperty(ImageUrlProperty);
            set => SetProperty(ImageUrlProperty, value);
        }

        [Fetch]
        private async Task Fetch(int id, [Inject] IPlayerDal dal)
        {
            var data = await dal.GetPlayerAsync(id)
                ?? throw new InvalidOperationException($"Player {id} not found");
            LoadProperties(data);
        }

        private void LoadProperties(Threa.Dal.Dto.Player data)
        {
            using (BypassPropertyChecks)
            {
                Id = data.Id;
                Name = data.Name;
                Email = data.Email;
                ImageUrl = data.ImageUrl;
            }
            BusinessRules.CheckRules();
        }

        [Insert]
        [Update]
        private async Task SaveAsync([Inject] IPlayerDal dal, [Inject] IUnitOfWork unitOfWork)
        {
            string? salt = null, hash = null;
            if (!string.IsNullOrWhiteSpace(NewPassword))
            {
                // Changing a password needs the current one, so a session left signed in
                // can't be used to take the account over (or to guess it: wrong ones lock out).
                // Checked and hashed before the save's transaction: a recorded failure must not
                // roll back with it, and BCrypt shouldn't hold the write lock.
                if (Id > 0 && await dal.GetPlayerAsync(Id) is { } current)
                    await PasswordAttempts.VerifyCurrentPasswordAsync(dal, unitOfWork, current, OldPassword,
                        "The current password is incorrect.");
                // Login verifies with BCrypt, so the password must be stored hashed
                salt = BCrypt.Net.BCrypt.GenerateSalt(12);
                hash = BCrypt.Net.BCrypt.HashPassword(NewPassword, salt);
            }

            // Update the stored player in place, read and written in one transaction:
            // SavePlayerAsync replaces the whole record, so a fresh DTO would wipe roles,
            // recovery Q&A and lockout state, and a copy read earlier could undo a failed
            // sign-in recorded meanwhile.
            var result = await unitOfWork.RunAsync(async () =>
            {
                var player = (Id > 0 ? await dal.GetPlayerAsync(Id) : null)
                    ?? new Threa.Dal.Dto.Player { Id = Id };
                player.Name = Name;
                player.Email = Email;
                player.ImageUrl = ImageUrl;
                if (hash != null)
                {
                    player.Salt = salt!;
                    player.HashedPassword = hash;
                    PasswordAttempts.Clear(player);
                }
                return await dal.SavePlayerAsync(player);
            });
            LoadProperty(IdProperty, result.Id);
            LoadProperty(NewPasswordProperty, string.Empty);
            LoadProperty(OldPasswordProperty, string.Empty);
        }
    }
}
