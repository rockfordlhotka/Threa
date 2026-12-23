using System;
using System.Linq;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Combat;

/// <summary>
/// Where unloaded rounds go: an existing loose stack to add them to, or a template for a new
/// stack (<see cref="FindHomeAsync"/>).
/// </summary>
/// <param name="Stack">The loose stack the rounds join, or null for a new stack.</param>
/// <param name="Template">The template a new stack is made of, or null when the rounds join a stack.</param>
public sealed record LooseAmmoHome(CharacterItem? Stack, ItemTemplate? Template);

/// <summary>
/// The one search for a loose-ammo home, shared by the reload service and the time system
/// (design/RANGED_WEAPONS_SCIFI.md "Mixed Rounds").
/// </summary>
public static class LooseAmmo
{
    /// <summary>
    /// The home for one run of unloaded rounds: an existing loose stack (not in a container) of
    /// exactly that template, else that template itself for a new stack. An unknown run (or one
    /// whose template is gone or no longer ammunition) is looked up by type as before: the first
    /// loose stack of the type, else the first template of the type. Null when there's neither.
    /// </summary>
    public static async Task<LooseAmmoHome?> FindHomeAsync(
        ICharacterItemDal items, IItemTemplateDal templates, int characterId, int templateId, string? ammoType)
    {
        if (templateId != 0)
        {
            ItemTemplate? template = null;
            try
            {
                template = await templates.GetTemplateAsync(templateId);
            }
            catch (NotFoundException)
            {
                // Gone since it was loaded: fall back to the type
            }

            if (template != null && template.ItemType == ItemType.Ammunition &&
                AmmunitionProperties.FromJson(template.CustomProperties) is not { IsContainer: true })
            {
                foreach (var item in await items.GetCharacterItemsAsync(characterId))
                {
                    if (item.ContainerItemId == null && item.ItemTemplateId == templateId &&
                        item.Template?.ItemType == ItemType.Ammunition)
                        return new LooseAmmoHome(item, null);
                }

                return new LooseAmmoHome(null, template);
            }
        }

        // An unknown kind (or a template that is gone or no longer ammunition): by type, as before
        if (string.IsNullOrEmpty(ammoType))
            return null;

        foreach (var item in await items.GetCharacterItemsAsync(characterId))
        {
            if (item.ContainerItemId != null || item.Template?.ItemType != ItemType.Ammunition)
                continue;
            var props = AmmunitionProperties.FromJson(item.Template.CustomProperties);
            if (props == null || props.IsContainer || !string.Equals(props.AmmoType, ammoType, StringComparison.OrdinalIgnoreCase))
                continue;
            return new LooseAmmoHome(item, null);
        }

        var byType = (await templates.GetTemplatesByTypeAsync(ItemType.Ammunition)).FirstOrDefault(t =>
            AmmunitionProperties.FromJson(t.CustomProperties) is { IsContainer: false } p &&
            string.Equals(p.AmmoType, ammoType, StringComparison.OrdinalIgnoreCase));
        return byType == null ? null : new LooseAmmoHome(null, byType);
    }
}
