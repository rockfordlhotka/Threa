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
        private async Task SaveAsync([Inject] IPlayerDal dal)
        {
            // Update the stored player in place: SavePlayerAsync replaces the whole
            // record, so a fresh DTO would wipe roles, recovery Q&A, lockout state, etc.
            var player = (Id > 0 ? await dal.GetPlayerAsync(Id) : null)
                ?? new Threa.Dal.Dto.Player { Id = Id };
            player.Name = Name;
            player.Email = Email;
            player.ImageUrl = ImageUrl;
            if (!string.IsNullOrWhiteSpace(NewPassword))
            {
                // Changing a password needs the current one, so a session left signed in
                // can't be used to take the account over
                if (!string.IsNullOrWhiteSpace(player.HashedPassword)
                    && (string.IsNullOrEmpty(OldPassword) || !BCrypt.Net.BCrypt.Verify(OldPassword, player.HashedPassword)))
                    throw new System.Security.SecurityException("The current password is incorrect.");

                // Login verifies with BCrypt, so the password must be stored hashed
                player.Salt = BCrypt.Net.BCrypt.GenerateSalt(12);
                player.HashedPassword = BCrypt.Net.BCrypt.HashPassword(NewPassword, player.Salt);
            }
            var result = await dal.SavePlayerAsync(player);
            LoadProperty(IdProperty, result.Id);
            LoadProperty(NewPasswordProperty, string.Empty);
            LoadProperty(OldPasswordProperty, string.Empty);
        }
    }
}
