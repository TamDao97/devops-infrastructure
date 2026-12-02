using CloudMart.Identity.Models;
using MongoDB.Driver;

namespace CloudMart.Identity.Data;

public sealed class UserRepository(IMongoDatabase database)
{
    private readonly IMongoCollection<User> _users = database.GetCollection<User>("users");

    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        var emailIndex = new CreateIndexModel<User>(
            Builders<User>.IndexKeys.Ascending(user => user.Email),
            new CreateIndexOptions { Unique = true, Name = "ux_users_email" });

        await _users.Indexes.CreateOneAsync(emailIndex, cancellationToken: cancellationToken);
    }

    public Task<User?> FindByEmailAsync(string email, CancellationToken cancellationToken = default) =>
        _users.Find(user => user.Email == email.Trim().ToLowerInvariant())
            .FirstOrDefaultAsync(cancellationToken)!;

    public Task<User?> FindByIdAsync(string id, CancellationToken cancellationToken = default) =>
        _users.Find(user => user.Id == id).FirstOrDefaultAsync(cancellationToken)!;

    public Task InsertAsync(User user, CancellationToken cancellationToken = default) =>
        _users.InsertOneAsync(user, cancellationToken: cancellationToken);

    public Task<long> CountAsync(CancellationToken cancellationToken = default) =>
        _users.CountDocumentsAsync(FilterDefinition<User>.Empty, cancellationToken: cancellationToken);
}
