using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Threa.Dal.Dto;

namespace Threa.Dal;

public interface ICharacterDal
{
    Character GetBlank();
    Task<List<Character>> GetCharactersAsync(int playerId);
    Task<List<Character>> GetAllCharactersAsync();
    /// <summary>
    /// The characters with these ids, in one query (ids with no row are simply not there: a character gone
    /// since its token was read gives the read no character to rebuild). The battle map reads a scene's
    /// tokens' characters with it (the third review's finding 5: one query per read, not one per token).
    /// </summary>
    Task<List<Character>> GetCharactersByIdsAsync(IEnumerable<int> ids);
    Task<List<Character>> GetNpcTemplatesAsync();
    /// <summary>
    /// Gets archived NPCs for the archive browser.
    /// </summary>
    Task<List<Character>> GetArchivedNpcsAsync();
    Task<Character> GetCharacterAsync(int id);
    Task<Character> SaveCharacterAsync(Character character);
    Task DeleteCharacterAsync(int id);
}