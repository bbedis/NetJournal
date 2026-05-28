Here’s a modern, production-ready guide to working with PostgreSQL jsonb using Dapper and Npgsql in .NET.
dotnet add package Npgsql
dotnet add package Dapper
# System.Text.Json is included by default in modern .NET


Recommended Approach: Npgsql Native JSONB Mapping (Npgsql 7+)

Npgsql 7+ includes built-in JSONB mapping that works transparently with Dapper. No custom Dapper handlers needed.
1. Configure DataSource & JSON Mapping

using Npgsql;

public record UserMetadata(string Theme, int NotificationLevel, Dictionary<string, string>? Preferences);
public record User(int Id, string Name, UserMetadata? Metadata);

// App startup / DI setup
var dataSource = new NpgsqlDataSourceBuilder("Host=localhost;Database=mydb;Username=postgres;Password=secret")
    .MapJsonb<UserMetadata>() // Automatically handles serialization/deserialization
    .Build();

// Register dataSource in DI or use directly



2. CRUD Operations with Dapper

await using var conn = dataSource.CreateConnection();

// INSERT
var newUser = new User(0, "Alice", new("Dark", 2, new() { ["lang"] = "en" }));
conn.Execute("""
    INSERT INTO users (name, metadata) 
    VALUES (@Name, @Metadata)
    """, newUser);

// SELECT
var user = conn.QueryFirstOrDefault<User>("SELECT id, name, metadata FROM users WHERE id = @Id", new { Id = 1 });
Console.WriteLine(user?.Metadata?.Theme); // "Dark"


Querying JSONB with PostgreSQL Operators

Use PostgreSQL's native JSONB operators safely with Dapper parameters:

// 1. Extract text field (->>)
var darkUsers = conn.Query<User>("""
    SELECT id, name, metadata FROM users 
    WHERE metadata->>'Theme' = @Theme
    """, new { Theme = "Dark" });

// 2. JSON containment (@>) - Best for partial matches
var filter = new { Theme = "Dark", Preferences = new Dictionary<string, string> { ["lang"] = "en" } };
var jsonFilter = System.Text.Json.JsonSerializer.Serialize(filter);

var matchedUsers = conn.Query<User>("""
    SELECT id, name, metadata FROM users 
    WHERE metadata @> @Filter::jsonb
    """, new { Filter = jsonFilter });

// 3. Check if key exists (?)
var hasLang = conn.ExecuteScalar<bool>("""
    SELECT metadata ? 'Preferences' FROM users WHERE id = @Id
    """, new { Id = 1 });



Alternative: Custom Dapper TypeHandler (For Npgsql <7 or specific needs)


using Dapper;
using System.Data;
using System.Text.Json;

public class JsonbTypeHandler<T> : SqlMapper.TypeHandler<T>
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public override void SetValue(IDbDataParameter parameter, T value)
    {
        parameter.Value = value != null ? JsonSerializer.Serialize(value, Options) : DBNull.Value;
        if (parameter is Npgsql.NpgsqlParameter np)
            np.NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Jsonb;
    }

    public override T Parse(object value)
    {
        if (value == null || value == DBNull.Value) return default!;
        return JsonSerializer.Deserialize<T>(value.ToString(), Options)!;
    }
}

// Register once at startup:
SqlMapper.AddTypeHandler(new JsonbTypeHandler<UserMetadata>());


Best Practices for Production


Topic
Recommendation
Indexing
Create a GIN index for fast JSONB queries: CREATE INDEX idx_users_metadata ON users USING GIN (metadata);
Case Sensitivity
PostgreSQL JSONB preserves case. Use PropertyNameCaseInsensitive = true in JsonSerializerOptions or normalize keys.
Null Handling
Make C# properties nullable (UserMetadata?). Dapper + Npgsql handle NULL jsonb → null automatically.
Performance
Reuse NpgsqlDataSource. Avoid serializing JSON manually for @> queries; pass as string + ::jsonb cast.
Validation
Add CHECK (jsonb_typeof(metadata) = 'object') in DB schema to enforce structure.


Complete Example Flow

// 1. Setup (once)
var ds = new NpgsqlDataSourceBuilder(connStr).MapJsonb<UserMetadata>().Build();

// 2. Query
await using var conn = ds.CreateConnection();
var users = conn.Query<User>("SELECT * FROM users WHERE metadata->>'Theme' = 'Light'");

// 3. Update specific JSONB path
conn.Execute("""
    UPDATE users 
    SET metadata = jsonb_set(metadata, '{Theme}', '"Midnight"', true)
    WHERE id = @Id
    """, new { Id = 42 });

