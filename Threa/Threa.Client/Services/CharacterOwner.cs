using GameMechanics;

namespace Threa.Services;

/// <summary>
/// The page that owns a character on screen (Play for the player, the GM's character modal) and
/// is the only one that saves it. Components below it change the owner's character and ask the
/// owner to save; the owner replaces its copy with the saved one (the data portal returns a new
/// instance) and passes it down again. Cascaded as a value, so the combat modes reach it through
/// any number of layers.
/// </summary>
public interface ICharacterOwner
{
    /// <summary>
    /// Saves the owner's character, one save at a time, and replaces the owner's copy with the
    /// saved one, which it returns. On failure the owner shows the error and returns null; its
    /// copy keeps the unsaved changes.
    /// </summary>
    Task<CharacterEdit?> SaveCharacterAsync();
}

public static class CharacterSaving
{
    /// <summary>
    /// Saves <paramref name="character"/> through its owner and returns the copy to keep using
    /// (the saved one; the unsaved one if the save failed). Without an owner it saves the copy
    /// itself and returns the saved one.
    /// </summary>
    public static async Task<CharacterEdit?> SaveAsync(ICharacterOwner? owner, CharacterEdit? character)
    {
        if (owner != null)
            return await owner.SaveCharacterAsync() ?? character;
        return character == null ? null : await character.SaveAsync();
    }
}
