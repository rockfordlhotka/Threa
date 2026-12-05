using GameMechanics;

namespace Threa.Services;

/// <summary>
/// The page that owns a character on screen (Play for the player, the GM's character modal) and
/// is the only one that saves it. Components below it change the character and ask the owner to
/// save; the owner keeps the saved copy (the data portal returns a new instance) and passes it
/// down again. Cascaded as a value, so the combat modes reach it through any number of layers.
/// </summary>
public interface ICharacterOwner
{
    /// <summary>
    /// Saves <paramref name="changed"/>, the instance a component changed, one save at a time, and
    /// makes the saved copy the owner's character; it's also returned. On failure the owner shows
    /// the error and returns null.
    /// </summary>
    Task<CharacterEdit?> SaveCharacterAsync(CharacterEdit changed);

    /// <summary>
    /// Runs <paramref name="change"/> (a command that changes the stored character on its own) and
    /// reloads the owner's character, inside the owner's save gate so an in-flight save can't
    /// write the old values back over it. Returns false, with the error shown, on failure.
    /// </summary>
    Task<bool> ChangeAndReloadAsync(Func<Task> change);

    /// <summary>
    /// The owner's character now: after a save refused as stale, the reloaded stored copy.
    /// </summary>
    CharacterEdit? CurrentCharacter { get; }
}

public static class CharacterSaving
{
    /// <summary>
    /// Saves <paramref name="character"/> through its owner and returns the copy to keep using:
    /// the saved one, or if the save failed the owner's current one (reloaded when the save was
    /// refused as stale, so the caller doesn't keep saving the stale copy). Without an owner it
    /// saves the copy itself and returns the saved one.
    /// </summary>
    public static async Task<CharacterEdit?> SaveAsync(ICharacterOwner? owner, CharacterEdit? character)
    {
        if (character == null) return null;
        if (owner != null)
            return await owner.SaveCharacterAsync(character) ?? owner.CurrentCharacter ?? character;
        return await character.SaveAsync();
    }

    /// <summary>
    /// Runs <paramref name="command"/> (a command that changes the stored character) through
    /// <paramref name="owner"/>, so the owner's copy reloads and no save of it is in flight
    /// meanwhile, or directly without an owner. Returns the command's error, for the caller (a
    /// dialog) to show itself, or null when the change was made.
    /// </summary>
    public static async Task<Exception?> RunCommandAsync(ICharacterOwner? owner, Func<Task> command)
    {
        Exception? error = null;
        bool ran = false;
        async Task Run()
        {
            ran = true;
            try
            {
                await command();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }
        if (owner != null)
            // A failed reload after the change is shown by the owner; the change was still made
            await owner.ChangeAndReloadAsync(Run);
        else
            await Run();
        // The owner can refuse without running it (it has no character loaded)
        if (!ran)
            return new ChangeNotMadeException("The change wasn't made: the character isn't loaded. Close it, open it again and retry.");
        return error;
    }
}

/// <summary>A change the page didn't make (its message is for the user, see <see cref="UserErrors"/>).</summary>
public sealed class ChangeNotMadeException(string message) : Exception(message);
