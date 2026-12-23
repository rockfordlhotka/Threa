using System;
using System.Threading.Tasks;
using Threa.Dal;
using Threa.Dal.Dto;

namespace GameMechanics.Combat;

/// <summary>
/// The magazine in a weapon (<see cref="WeaponAmmoState.LoadedMagazineId"/>). Loading one moves its rounds
/// into the weapon (<see cref="WeaponAmmoState.MagazineRoundsMoved"/>), so each round is counted once.
/// </summary>
internal static class LoadedMagazine
{
    /// <summary>
    /// The weapon's magazine, with the loaded rounds counted once: in the weapon. A weapon loaded before
    /// that was recorded may have them in the magazine's count too; they are taken out of it here, and
    /// saved with <paramref name="save"/>. Call it before rounds are added to or taken out of the weapon.
    /// Null when no magazine is in the weapon; one that's gone, or isn't <paramref name="ownerId"/>'s,
    /// is let go (the rounds stay in the weapon). The caller saves the weapon when true is returned in
    /// <c>Changed</c>, or with its own change.
    /// </summary>
    public static async Task<(CharacterItem? Magazine, bool Changed)> SettleAsync(
        ICharacterItemDal items, int ownerId, WeaponAmmoState weapon, Func<CharacterItem, Task> save)
    {
        if (weapon.LoadedMagazineId is not { } magazineId)
            return (null, false);

        CharacterItem? magazine = null;
        try
        {
            magazine = await items.GetItemAsync(magazineId);
        }
        catch (NotFoundException)
        {
            // Gone: let go below
        }

        if (magazine == null || magazine.OwnerCharacterId != ownerId)
        {
            weapon.LoadedMagazineId = null;
            weapon.MagazineRoundsMoved = false;
            return (null, true);
        }

        if (weapon.MagazineRoundsMoved)
            return (magazine, false);

        // Older data doesn't say whether the rounds were moved, but a magazine with fewer rounds than the
        // weapon can't include them
        var state = AmmoContainerState.FromJson(magazine.CustomProperties);
        if (weapon.LoadedAmmo > 0 && state.LoadedAmmo >= weapon.LoadedAmmo)
        {
            state.TakeRounds(weapon.LoadedAmmo);
            magazine.CustomProperties = AmmoContainerState.MergeIntoCustomProperties(magazine.CustomProperties, state);
            await save(magazine);
        }
        weapon.MagazineRoundsMoved = true;
        return (magazine, true);
    }
}
