using Microsoft.EntityFrameworkCore;

namespace Ashgate.Backend.Data;

public sealed class AshgateDbContext(DbContextOptions<AshgateDbContext> options) : DbContext(options);
