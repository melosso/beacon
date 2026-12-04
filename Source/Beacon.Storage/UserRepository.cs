using System.Data;
using System.Data.Common;
using Beacon.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Storage;

public sealed class UserRepository {
    private readonly BeaconDbContext _context;

    public UserRepository(BeaconDbContext context)
    {
        _context = context;
    }

    public async Task<User?> FindByIdAsync(Guid id)
    {
        return await _context.Users.FindAsync(id);
    }

    public async Task UpdateUsernameAsync(Guid id, string username)
    {
        var user = await _context.Users.FindAsync(id);
        if (user != null)
        {
            user.Username = username;
            user.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
        }
    }

    public async Task<User?> FindByUsernameAsync(string username)
    {
        var lower = username.ToLowerInvariant();
        return await _context.Users
            .FirstOrDefaultAsync(u => u.Username.ToLower() == lower);
    }

    public async Task<User?> FindByApiKeyHashAsync(string hash)
    {
        return await _context.Users
            .FirstOrDefaultAsync(u => u.ApiKeyHash == hash);
    }

    public async Task<IList<User>> GetAllAsync()
    {
        return await _context.Users
            .OrderByDescending(u => u.CreatedAt)
            .ToListAsync();
    }

    public async Task<User> CreateAsync(string username, string passwordHash, string salt, string role, string apiKeyHash)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = username,
            PasswordHash = passwordHash,
            Salt = salt,
            Role = role,
            ApiKeyHash = apiKeyHash,
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow
        };
        await _context.Users.AddAsync(user);
        await _context.SaveChangesAsync();
        return user;
    }

    public async Task UpdatePasswordAsync(Guid id, string newHash, string newSalt)
    {
        var user = await _context.Users.FindAsync(id);
        if (user != null)
        {
            user.PasswordHash = newHash;
            user.Salt = newSalt;
            user.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
        }
    }

    public async Task UpdateApiKeyAsync(Guid id, string newApiKeyHash)
    {
        var user = await _context.Users.FindAsync(id);
        if (user != null)
        {
            user.ApiKeyHash = newApiKeyHash;
            user.UpdatedAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
        }
    }

    /// <summary>Sets the role. Returns false if the change removes the last enabled admin or conflicts with a concurrent change.</summary>
    public Task<bool> TryUpdateRoleAsync(Guid id, string role) =>
        KeepAdminAsync(id, removesAdmin: role != "admin", users => users.ExecuteUpdateAsync(set => set
            .SetProperty(u => u.Role, role)
            .SetProperty(u => u.UpdatedAt, DateTime.UtcNow)));

    /// <summary>Deletes the user. Returns false if the user is the last enabled admin or the delete conflicts with a concurrent change.</summary>
    public Task<bool> TryDeleteAsync(Guid id) =>
        KeepAdminAsync(id, removesAdmin: true, users => users.ExecuteDeleteAsync());

    // Serializable: two admins demoting or deleting each other at once leave one admin.
    private async Task<bool> KeepAdminAsync(Guid id, bool removesAdmin, Func<IQueryable<User>, Task<int>> change)
    {
        try
        {
            await using var tx = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var target = _context.Users.Where(u => u.Id == id);
            if (removesAdmin && await target.AnyAsync(u => u.Role == "admin" && u.IsEnabled)
                && !await _context.Users.AnyAsync(u => u.Id != id && u.Role == "admin" && u.IsEnabled))
                return false;
            await change(target);
            await tx.CommitAsync();
            return true;
        }
        catch (DbException)
        {
            return false;
        }
    }

    public async Task SetLastLoginAsync(Guid id)
    {
        var user = await _context.Users.FindAsync(id);
        if (user != null)
        {
            user.LastLoginAt = DateTime.UtcNow;
            await _context.SaveChangesAsync();
        }
    }


    public async Task<int> CountAsync()
    {
        return await _context.Users.CountAsync();
    }
}
