using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Csla;
using Csla.Rules.CommonRules;
using Threa.Dal;

namespace GameMechanics.Player
{
    [Serializable]
    public class PlayerEdit : BusinessBase<PlayerEdit>
    {
        /// <summary>Who may do what with this object: see GameMechanics.Security.AccessChecks.</summary>
        [Csla.ObjectAuthorizationRules]
        public static void AddObjectAuthorizationRules(Csla.Rules.IAddObjectAuthorizationRulesContext context)
        {
            Csla.Rules.BusinessRules.AddRule(typeof(PlayerEdit), new GameMechanics.Security.IsCallerRule(Csla.Rules.AuthorizationActions.GetObject, 0));
            Csla.Rules.BusinessRules.AddRule(typeof(PlayerEdit), new GameMechanics.Security.IsCallerRule(Csla.Rules.AuthorizationActions.EditObject, IdProperty));
        }

        public static readonly PropertyInfo<int> IdProperty = RegisterProperty<int>(nameof(Id));
        public int Id
        {
            get => GetProperty(IdProperty);
            private set => LoadProperty(IdProperty, value);
        }

        public static readonly PropertyInfo<string> NameProperty = RegisterProperty<string>(nameof(Name));
        [Required]
        public string Name
        {
            get => GetProperty(NameProperty);
            set => SetProperty(NameProperty, value);
        }

        public static readonly PropertyInfo<string> EmailProperty = RegisterProperty<string>(nameof(Email));
        public string Email
        {
            get => GetProperty(EmailProperty);
            private set => LoadProperty(EmailProperty, value);
        }

        public static readonly PropertyInfo<string> ImageUrlProperty = RegisterProperty<string>(nameof(ImageUrl));
        public string ImageUrl
        {
            get => GetProperty(ImageUrlProperty);
            set => SetProperty(ImageUrlProperty, value);
        }

        public static readonly PropertyInfo<string> ContactEmailProperty = RegisterProperty<string>(nameof(ContactEmail));
        public string ContactEmail
        {
            get => GetProperty(ContactEmailProperty);
            set => SetProperty(ContactEmailProperty, value);
        }

        public static readonly PropertyInfo<bool> UseGravatarProperty = RegisterProperty<bool>(nameof(UseGravatar));
        public bool UseGravatar
        {
            get => GetProperty(UseGravatarProperty);
            set => SetProperty(UseGravatarProperty, value);
        }

        // The player's own map colours (design/NPC_DISPOSITION.md "The map"): empty string = the
        // default colour (stored as null); each is #rrggbb or empty, checked below
        public static readonly PropertyInfo<string> MapColorPcProperty = RegisterProperty<string>(nameof(MapColorPc));
        /// <summary>A player character's token ring colour (#rrggbb), empty for the default.</summary>
        public string MapColorPc
        {
            get => GetProperty(MapColorPcProperty);
            set => SetProperty(MapColorPcProperty, value);
        }

        public static readonly PropertyInfo<string> MapColorMineProperty = RegisterProperty<string>(nameof(MapColorMine));
        /// <summary>The viewer's own tokens' ring colour (#rrggbb), empty for the default.</summary>
        public string MapColorMine
        {
            get => GetProperty(MapColorMineProperty);
            set => SetProperty(MapColorMineProperty, value);
        }

        public static readonly PropertyInfo<string> MapColorHostileProperty = RegisterProperty<string>(nameof(MapColorHostile));
        /// <summary>A hostile NPC's ring colour (#rrggbb), empty for the default.</summary>
        public string MapColorHostile
        {
            get => GetProperty(MapColorHostileProperty);
            set => SetProperty(MapColorHostileProperty, value);
        }

        public static readonly PropertyInfo<string> MapColorNeutralProperty = RegisterProperty<string>(nameof(MapColorNeutral));
        /// <summary>A neutral NPC's ring colour (#rrggbb), empty for the default.</summary>
        public string MapColorNeutral
        {
            get => GetProperty(MapColorNeutralProperty);
            set => SetProperty(MapColorNeutralProperty, value);
        }

        public static readonly PropertyInfo<string> MapColorFriendlyProperty = RegisterProperty<string>(nameof(MapColorFriendly));
        /// <summary>A friendly NPC's ring colour (#rrggbb), empty for the default.</summary>
        public string MapColorFriendly
        {
            get => GetProperty(MapColorFriendlyProperty);
            set => SetProperty(MapColorFriendlyProperty, value);
        }

        public static readonly PropertyInfo<string> SecretQuestionProperty = RegisterProperty<string>(nameof(SecretQuestion));
        public string SecretQuestion
        {
            get => GetProperty(SecretQuestionProperty);
            set => SetProperty(SecretQuestionProperty, value);
        }

        public static readonly PropertyInfo<string> SecretAnswerProperty = RegisterProperty<string>(nameof(SecretAnswer));
        /// <summary>
        /// A NEW secret answer; blank keeps the stored one. The stored answer is never loaded
        /// (it would be sent to the browser).
        /// </summary>
        public string SecretAnswer
        {
            get => GetProperty(SecretAnswerProperty);
            set => SetProperty(SecretAnswerProperty, value);
        }

        public static readonly PropertyInfo<string> CurrentPasswordProperty = RegisterProperty<string>(nameof(CurrentPassword));
        /// <summary>
        /// The player's current password, needed to change the secret question or answer: with
        /// the answer you can reset the password, so changing it must need the password too.
        /// </summary>
        public string CurrentPassword
        {
            get => GetProperty(CurrentPasswordProperty);
            set => SetProperty(CurrentPasswordProperty, value);
        }

        protected override void AddBusinessRules()
        {
            base.AddBusinessRules();

            // Display name validation
            BusinessRules.AddRule(new Required(NameProperty)
                { MessageText = "Display name is required" });
            BusinessRules.AddRule(new MinLength(NameProperty, 1)
                { MessageText = "Display name is required" });
            BusinessRules.AddRule(new MaxLength(NameProperty, 50)
                { MessageText = "Display name cannot exceed 50 characters" });
            BusinessRules.AddRule(new NoProfanityRule(NameProperty));

            // Secret question validation
            BusinessRules.AddRule(new MaxLength(SecretQuestionProperty, 200)
                { MessageText = "Secret question cannot exceed 200 characters" });
            BusinessRules.AddRule(new MaxLength(SecretAnswerProperty, 100)
                { MessageText = "Secret answer cannot exceed 100 characters" });

            // Map colours (design/NPC_DISPOSITION.md): each empty (the default colour) or #rrggbb
            foreach (var property in new[] { MapColorPcProperty, MapColorMineProperty, MapColorHostileProperty,
                         MapColorNeutralProperty, MapColorFriendlyProperty })
                BusinessRules.AddRule(new MapColorRule(property));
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
                ContactEmail = data.ContactEmail;
                UseGravatar = data.UseGravatar;
                var colors = data.MapColors;
                MapColorPc = colors?.PlayerCharacter ?? string.Empty;
                MapColorMine = colors?.Mine ?? string.Empty;
                MapColorHostile = colors?.Hostile ?? string.Empty;
                MapColorNeutral = colors?.Neutral ?? string.Empty;
                MapColorFriendly = colors?.Friendly ?? string.Empty;
                SecretQuestion = data.SecretQuestion;
                SecretAnswer = string.Empty;
                CurrentPassword = string.Empty;
            }
            BusinessRules.CheckRules();
        }

        [Insert]
        [Update]
        private async Task SaveAsync([Inject] IPlayerDal dal, [Inject] IUnitOfWork unitOfWork)
        {
            var question = SecretQuestion ?? string.Empty;
            var newAnswer = (SecretAnswer ?? string.Empty).Trim().ToLowerInvariant();
            var stored = Id > 0 ? await dal.GetPlayerAsync(Id) : null;
            bool questionChanged = question != (stored?.SecretQuestion ?? string.Empty);
            if (questionChanged && question.Length > 0 && newAnswer.Length == 0)
                throw new InvalidOperationException("Enter the answer to the new secret question.");
            bool recoveryChanged = questionChanged || newAnswer.Length > 0;
            // Checked before the save's transaction, so a recorded failure doesn't roll back with it
            if (recoveryChanged && stored != null)
                await PasswordAttempts.VerifyCurrentPasswordAsync(dal, unitOfWork, stored, CurrentPassword,
                    "Enter your current password to change the secret question or answer.");

            // Update the stored player in place, read and written in one transaction:
            // SavePlayerAsync replaces the whole record, so a fresh DTO would wipe the password
            // hash, roles, IsEnabled and lockout state, and a copy read earlier could undo a
            // failed sign-in recorded meanwhile. (A new answer is hashed inside the save: rare
            // enough that holding the write lock for it doesn't matter.)
            var result = await unitOfWork.RunAsync(async () =>
            {
                var player = (Id > 0 ? await dal.GetPlayerAsync(Id) : null)
                    ?? new Threa.Dal.Dto.Player { Id = Id };
                player.Name = Name;
                player.Email = Email;
                player.ImageUrl = ImageUrl;
                player.ContactEmail = ContactEmail;
                player.UseGravatar = UseGravatar;
                player.MapColors = BuildMapColors();
                player.SecretQuestion = question;
                if (newAnswer.Length > 0)
                {
                    // Stored trimmed and lowercase, as registration does and recovery expects
                    player.SecretAnswer = newAnswer;
                }
                if (recoveryChanged)
                    PasswordAttempts.Clear(player);
                return await dal.SavePlayerAsync(player);
            });
            LoadProperty(IdProperty, result.Id);
            LoadProperty(SecretAnswerProperty, string.Empty);
            LoadProperty(CurrentPasswordProperty, string.Empty);
        }

        /// <summary>
        /// The five map colours as stored (design/NPC_DISPOSITION.md "The map"): each empty string
        /// is null (the default colour); with none set there is no MapColors at all, the shape an
        /// existing row has.
        /// </summary>
        private Threa.Dal.Dto.PlayerMapColors? BuildMapColors()
        {
            var colors = new Threa.Dal.Dto.PlayerMapColors
            {
                PlayerCharacter = NullIfEmpty(MapColorPc),
                Mine = NullIfEmpty(MapColorMine),
                Hostile = NullIfEmpty(MapColorHostile),
                Neutral = NullIfEmpty(MapColorNeutral),
                Friendly = NullIfEmpty(MapColorFriendly)
            };
            return colors.PlayerCharacter is null && colors.Mine is null && colors.Hostile is null
                && colors.Neutral is null && colors.Friendly is null ? null : colors;
        }

        private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>
    /// A map colour property (design/NPC_DISPOSITION.md "The map"): empty (the default colour) or
    /// #rrggbb; anything else fails the rule and with it IsSavable.
    /// </summary>
    public sealed class MapColorRule : Csla.Rules.BusinessRule
    {
        private static readonly System.Text.RegularExpressions.Regex Pattern = new("^#[0-9a-fA-F]{6}$");

        public MapColorRule(Csla.Core.IPropertyInfo primaryProperty)
            : base(primaryProperty)
        {
            InputProperties.Add(primaryProperty);
        }

        protected override void Execute(Csla.Rules.IRuleContext context)
        {
            var value = PrimaryProperty is { } property ? (string?)context.InputPropertyValues[property] : null;
            if (!string.IsNullOrEmpty(value) && !Pattern.IsMatch(value))
                context.AddErrorResult("Map colours must be a hex colour like #d55e00, or empty for the default");
        }
    }
}
