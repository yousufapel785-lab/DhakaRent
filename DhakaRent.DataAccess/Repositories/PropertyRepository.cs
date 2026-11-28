
using DhakaRent.DataAccess.Context;
using DhakaRent.Entities.Enums;
using DhakaRent.Entities.Models;
using DhakaRent.Facade.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace DhakaRent.DataAccess.Repositories
{
    public class PropertyRepository : IPropertyRepository
    {
        private readonly ApplicationDbContext _context;

        public PropertyRepository(ApplicationDbContext context)
        {
            _context = context;
        }

        // Retrieve a property by its ID
        public async Task<Property?> GetByIdAsync(int id)
        {
            return await _context.Properties
                .Include(p => p.Media)
                .Include(p => p.Unit)!.ThenInclude(u => u!.Floor).ThenInclude(f => f.Building)
                .FirstOrDefaultAsync(p => p.Id == id);
        }

        // Retrieve all properties
        public async Task<IEnumerable<Property>> GetAllAsync()
        {
            return await _context.Properties
                .AsNoTracking()
                .ToListAsync();
        }

        // Retrieve properties belonging to a specific owner
        public async Task<IEnumerable<Property>> GetByOwnerIdAsync(
            string ownerId)
        {
            return await _context.Properties
                .AsNoTracking()
                .Where(p => p.OwnerId == ownerId)
                .ToListAsync();
        }
        public async Task<IEnumerable<Property>> GetByStatusAsync(
            ListingStatus status)
        {
            return await _context.Properties
                .AsNoTracking()
                .Where(p => p.ListingStatus == status)
                .OrderByDescending(p => p.CreatedAt)
                .ThenByDescending(p => p.Id)
    
                .ToListAsync();
        }
        // Add a new property
        public async Task AddAsync(Property property)
        {
            await _context.Properties.AddAsync(property);
        }

        // Update an existing property
        public void Update(Property property)
        {
            if (_context.Entry(property).State == EntityState.Detached)
                _context.Properties.Update(property);
        }

        // Delete a property
        public void Delete(Property property)
        {
            _context.Properties.Remove(property);
        }

        // Save database changes
        public async Task SaveChangesAsync()
        {
            await _context.SaveChangesAsync();
        }

        public async Task<IEnumerable<Property>> SearchApprovedPropertiesAsync(
            string? area,
            PropertyType? propertyType,
            decimal? minRent,
            decimal? maxRent,
            int? bedrooms)
        {
            // Start with approved properties only
            var query = _context.Properties
                .AsNoTracking()
                .Include(p => p.Media)
                .Where(p => p.ListingStatus == ListingStatus.Approved && (p.Unit == null ||
                    p.Unit.OccupancyStatus == UnitOccupancyStatus.Vacant && !p.Unit.Floor.Building.IsArchived));

            // Filter by area
            if (!string.IsNullOrWhiteSpace(area))
            {
                var searchArea = area.Trim();

                query = query.Where(p =>
                    p.Area.Contains(searchArea));
            }

            // Filter by property type
            if (propertyType.HasValue)
            {
                query = query.Where(p =>
                    p.PropertyType == propertyType.Value);
            }

            // Filter by minimum rent
            if (minRent.HasValue)
            {
                query = query.Where(p =>
                    p.MonthlyRent >= minRent.Value);
            }

            // Filter by maximum rent
            if (maxRent.HasValue)
            {
                query = query.Where(p =>
                    p.MonthlyRent <= maxRent.Value);
            }

            // Filter by bedrooms
            if (bedrooms.HasValue)
            {
                query = query.Where(p =>
                    p.Bedrooms == bedrooms.Value);
            }

            // Execute query in SQL Server
            return await query
                .OrderByDescending(p => p.CreatedAt)
                .ToListAsync();
        }

        // Retrieve multiple properties using their IDs.
        // Used by Inquiry, Wishlist and other UI features.
        public async Task<IReadOnlyDictionary<int, Property>>
            GetByIdsAsync(IReadOnlyCollection<int> propertyIds)
        {
            // Step A: Validate input.
            ArgumentNullException.ThrowIfNull(propertyIds);

            // Step B: Remove invalid and duplicate IDs.
            int[] ids = propertyIds
                .Where(id => id > 0)
                .Distinct()
                .ToArray();

            // Step C: Return empty dictionary when no IDs exist.
            if (ids.Length == 0)
            {
                return new Dictionary<int, Property>();
            }

            // Step D: Retrieve properties in a single query.
            var properties = await _context.Properties
                .AsNoTracking()
                .Include(p => p.Unit!).ThenInclude(u => u.Floor.Building)
                .Where(p => ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id);

            // Step E: Return properties indexed by ID.
            return properties;
        }

    }
}
