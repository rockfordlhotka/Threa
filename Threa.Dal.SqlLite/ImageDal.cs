using Microsoft.Data.Sqlite;

namespace Threa.Dal.Sqlite;

public class ImageDal : IImageDal
{
    private readonly SqliteDatabase _db;

    public ImageDal(SqliteDatabase db)
    {
        _db = db;
    }

    public async Task<int> AddImage(string data)
    {
        using var connection = _db.Open();
        try
        {
            using var command = connection.CreateCommand("INSERT INTO Images (Image) VALUES (@Image) RETURNING Id");
            command.Parameters.AddWithValue("@Image", data);
            return Convert.ToInt32(await command.ExecuteScalarAsync());
        }
        catch (Exception ex)
        {
            throw new OperationFailedException("Error adding image", ex);
        }
    }

    public async Task DeleteImage(int id)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "DELETE FROM Images WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id);
            await command.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error deleting image {id}", ex);
        }
    }

    public async Task<string> GetImage(int id)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "SELECT Image FROM Images WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id);
            using var reader = await command.ExecuteReaderAsync();
            if (!reader.Read())
                throw new NotFoundException($"Image {id}");
            return reader.GetString(0);
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error getting image {id}", ex);
        }
    }

    public async Task UpdateImage(int id, string data)
    {
        using var connection = _db.Open();
        try
        {
            var sql = "UPDATE Images SET Image = @Image WHERE Id = @Id";
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("@Id", id);
            command.Parameters.AddWithValue("@Image", data);
            if (await command.ExecuteNonQueryAsync() == 0)
                throw new NotFoundException($"Image {id}");
        }
        catch (NotFoundException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new OperationFailedException($"Error updating image {id}", ex);
        }
    }
}
