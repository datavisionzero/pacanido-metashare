using Metashare.Core.Catalog;
using Metashare.Core.Members;
using Metashare.Core.Security;
using Metashare.Server.Data;
using Metashare.Server.Features.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

namespace Metashare.Extended.Tests.Load;

/// <summary>The size and spread of a generated catalog.</summary>
public sealed record CatalogShape(int Videos, int People, int Studios, int Tags, int Seed = 20270301)
{
    /// <summary>The M6-08 catalog: 100,000 published videos.</summary>
    public static readonly CatalogShape Capacity = new(100_000, 20_000, 1_500, 400);
}

/// <summary>What the generator wrote, kept in test memory for the traffic and the invariant checks.</summary>
public sealed class GeneratedCatalog
{
    public required string[] VideoIds { get; init; }

    public required string[] VideoTitles { get; init; }

    public required string[] PersonIds { get; init; }

    public required string[] PersonNames { get; init; }

    /// <summary>Alternative names of people that have one, with the person's index.</summary>
    public required (int Person, string Alias)[] PersonAliases { get; init; }

    public required string[] StudioIds { get; init; }

    public required string[] TagIds { get; init; }

    /// <summary>Every generated OSHash and the video it belongs to. Synthetic values, never a member's file.</summary>
    public required Dictionary<string, string> VideoByHash { get; init; }

    public required int Versions { get; init; }

    public required int Links { get; init; }

    public required int Names { get; init; }

    public required TimeSpan Duration { get; init; }
}

/// <summary>
/// Test-only catalog generator for the load suite (M6-08). It builds published videos, people, studios, and tags with
/// the server's own document types and derivation code (<see cref="RecordDocuments"/>, <see cref="NameNormalizer"/>,
/// <see cref="IndexRows"/>), then writes the rows that publication would write straight to PostgreSQL with binary COPY,
/// taking table and column names from the EF Core model so the rows follow the schema. It lives only in the extended
/// test project: the release image contains neither this class nor any route or command that loads records (decision
/// record 0006, fixture isolation).
/// </summary>
public static class CatalogGenerator
{
    private static readonly string[] Adjectives =
    [
        "Amber", "Silent", "Velvet", "Northern", "Golden", "Hidden", "Broken", "Crimson", "Distant", "Electric", "Frozen",
        "Gentle", "Hollow", "Iron", "Jade", "Lonely", "Midnight", "Neon", "Open", "Painted", "Quiet", "Restless", "Salt",
        "Tender", "Untamed", "Vivid", "Wild", "Young", "Copper", "Paper", "Silver", "Scarlet", "Faded", "Burning", "Hazy",
        "Lucky", "Marble", "Olive", "Rusty", "Stormy", "Sunlit", "Twilight", "Wandering", "Winter", "Summer", "Autumn",
        "Spring", "Cobalt", "Ivory", "Lunar",
    ];

    private static readonly string[] Nouns =
    [
        "Harbor", "Meadow", "Lantern", "Thicket", "Quarry", "Summit", "Willow", "Canal", "Furnace", "Orchid", "Bridge",
        "Canyon", "Desert", "Echo", "Forest", "Garden", "Horizon", "Island", "Junction", "Kingdom", "Lighthouse", "Mirror",
        "Nightfall", "Ocean", "Pavilion", "Railway", "Station", "Tide", "Valley", "Window", "Orchard", "Avenue", "Balcony",
        "Cathedral", "Delta", "Estate", "Ferry", "Glacier", "Hotel", "Lagoon", "Market", "Observatory", "Pier", "Rooftop",
        "Studio", "Terrace", "Tunnel", "Vineyard", "Workshop", "Yard",
    ];

    private static readonly string[] Endings =
    [
        "at Dawn", "at Dusk", "in Spring", "Stories", "Sessions", "Diaries", "Revisited", "After Dark", "by the Sea",
        "in the Rain", "Part Two", "Reunion", "Weekend", "Encounter", "Getaway", "Nights", "Morning", "Secrets", "Letters",
        "Postcards", "", "", "", "", "", "", "", "", "", "",
    ];

    private static readonly string[] FirstNames =
    [
        "Ada", "Bruno", "Celia", "Dario", "Elena", "Felix", "Greta", "Hugo", "Ines", "Jonas", "Klara", "Lukas", "Mara",
        "Nico", "Olga", "Paolo", "Quinn", "Rosa", "Stefan", "Tamara", "Umberto", "Vera", "Wim", "Xenia", "Yara", "Zeno",
        "Amelie", "Bastian", "Chiara", "Dominik", "Emilia", "Fabian", "Gloria", "Henrik", "Ilse", "Jürgen", "Katja",
        "Leon", "Mila", "Noah", "Odette", "Pia", "Ralf", "Sofia", "Tobias", "Ulla", "Viktor", "Wanda", "Yusuf", "Zoe",
        "Anouk", "Benedikt", "Carmen", "Desirée", "Eero", "Frida", "Gustav", "Helena", "Ivo", "Jana", "Kasimir", "Lena",
        "Matteo", "Nadia", "Oskar", "Paloma", "Rafael", "Selma", "Theo", "Ursula", "Valentin", "Wilma", "Ximena", "Yves",
        "Zlata", "Aurelio", "Bianca", "Cosima", "Dmitri", "Esther", "Florian", "Gabriela", "Hannes", "Irene", "Jakob",
        "Kira", "Linus", "Margot", "Nils", "Orla", "Philippa", "Reto", "Saskia", "Till", "Uma", "Vinzenz", "Wiebke",
        "Yannick", "Zita",
    ];

    private static readonly string[] LastNames =
    [
        "Müller", "Schmidt", "Varga", "Lindqvist", "Reyes", "Novak", "Rossi", "Dubois", "Kowalski", "Jansen", "Horvath",
        "Fischer", "Weber", "Moreau", "Costa", "Nieminen", "Andersen", "Petrov", "Silva", "Bauer", "Keller", "Huber",
        "Wagner", "Becker", "Hoffmann", "Schulz", "Koch", "Richter", "Klein", "Wolf", "Schröder", "Neumann", "Schwarz",
        "Zimmermann", "Braun", "Krüger", "Hofmann", "Hartmann", "Lange", "Schmitt", "Werner", "Krause", "Meier", "Lehmann",
        "Köhler", "Herrmann", "König", "Walter", "Mayer", "Kaiser", "Fuchs", "Peters", "Lang", "Scholz", "Möller", "Weiß",
        "Jung", "Hahn", "Vogel", "Friedrich", "Keller", "Günther", "Frank", "Berger", "Winkler", "Roth", "Beck", "Lorenz",
        "Baumann", "Franke", "Albrecht", "Schuster", "Simon", "Ludwig", "Böhm", "Winter", "Kraus", "Martin", "Schumacher",
        "Krämer", "Vogt", "Stein", "Jäger", "Otto", "Sommer", "Groß", "Seidel", "Heinrich", "Brandt", "Haas", "Schreiber",
        "Graf", "Schulte", "Dietrich", "Ziegler", "Kuhn", "Kühn", "Pohl", "Engel", "Horn", "Busch", "Bergmann", "Thomas",
        "Voigt", "Sauer", "Arnold", "Wolff", "Pfeiffer", "Moreno", "Navarro", "Romero", "Alonso", "Gutierrez", "Ortega",
        "Delgado", "Castro", "Ortiz", "Rubio", "Marín", "Sanz", "Iglesias", "Nuñez", "Medina", "Garrido", "Cortés",
        "Castillo", "Santos", "Lozano", "Guerrero", "Cano", "Prieto", "Méndez", "Cruz", "Calvo", "Gallego", "Vidal",
        "León", "Herrera", "Márquez", "Peña", "Flores", "Cabrera", "Campos", "Vega", "Fuentes", "Carrasco", "Diez",
        "Caballero", "Reyes", "Nieto", "Aguilar", "Pascual", "Santana", "Herrero", "Lorenzo", "Montero", "Hidalgo",
        "Giménez", "Ibáñez", "Ferrer", "Durán", "Santiago", "Benítez", "Mora", "Vicente", "Vargas", "Arias", "Carmona",
        "Crespo", "Román", "Pastor", "Soto", "Sáez", "Velasco", "Moya", "Soler", "Parra", "Esteban", "Bravo", "Gallardo",
        "Rojas",
    ];

    private static readonly string[] TagWords =
    [
        "outdoor", "indoor", "studio", "amateur", "classic", "vintage", "interview", "behind the scenes", "pov",
        "solo", "couple", "group", "travel", "beach", "city", "night", "daylight", "rain", "snow", "kitchen", "garden",
        "office", "hotel", "car", "boat", "train", "music", "dance", "costume", "uniform", "cosplay", "roleplay",
        "romantic", "playful", "slow", "fast", "long", "short", "remastered", "4k", "compilation", "trailer", "feature",
        "series", "episode", "pilot", "finale", "bonus", "extended", "uncut",
    ];

    private static readonly (int Width, int Height, string? Label)[] Resolutions =
    [
        (1920, 1080, "1080p"), (1280, 720, "720p"), (3840, 2160, "2160p"), (854, 480, null), (1920, 1080, null),
    ];

    /// <summary>Writes the catalog into the share's database in a few large COPY operations.</summary>
    public static async Task<GeneratedCatalog> WriteAsync(
        IServiceProvider services, string connectionString, CatalogShape shape, Guid authorId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        var random = new Random(shape.Seed);
        var records = new List<RecordEntity>(shape.Videos + shape.People + shape.Studios + shape.Tags);
        var revisions = new List<RecordRevisionEntity>(records.Capacity);
        var names = new List<RecordNameEntity>(records.Capacity * 2);
        var links = new List<RecordLinkEntity>(shape.Videos * 8);
        var versions = new List<VideoVersionEntity>(shape.Videos * 2);
        var associations = new List<HashAssociationEntity>(shape.Videos * 2);
        var oldest = now.AddYears(-3);

        DateTimeOffset CreatedAt() => oldest.AddSeconds(random.NextDouble() * (now - oldest).TotalSeconds * 0.999);

        void Add(RecordDocument document, DateTimeOffset createdAt, string? id = null)
        {
            id ??= Secrets.NewId(PublicationService.RecordIdLength);
            var json = RecordDocuments.Serialize(document);
            records.Add(new RecordEntity
            {
                Id = id,
                Type = document.Type.ToWire(),
                State = RecordStates.Published,
                Revision = 1,
                Document = json,
                SortKey = NameNormalizer.Normalize(document.Label),
                PublishedOn = document is VideoDocument { PublishedOn: { } day } ? DateOnly.Parse(day, System.Globalization.CultureInfo.InvariantCulture) : null,
                CreatedAt = createdAt,
                UpdatedAt = createdAt,
            });
            revisions.Add(new RecordRevisionEntity
            {
                RecordId = id,
                Revision = 1,
                Document = json,
                Kind = RevisionKinds.Direct,
                AuthorId = authorId,
                PublishedAt = createdAt,
            });
            names.AddRange(IndexRows.Names(id, document));
            links.AddRange(IndexRows.Links(id, document));
        }

        // People: unique full names, about one in seven with an alternative (stage) name.
        var personIds = new string[shape.People];
        var personNames = new string[shape.People];
        var aliases = new List<(int, string)>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < shape.People; i++)
        {
            string name;
            do
            {
                name = $"{Pick(random, FirstNames)} {Pick(random, LastNames)}";
                if (usedNames.Contains(name))
                {
                    name = $"{Pick(random, FirstNames)} {(char)('A' + random.Next(26))}. {Pick(random, LastNames)}";
                }
            }
            while (!usedNames.Add(name));
            string[]? alternative = null;
            if (random.Next(7) == 0)
            {
                var alias = $"{Pick(random, FirstNames)} {Pick(random, Nouns)}{Pick(random, ["", "s", "field", "wood", "stone"])}";
                alternative = [alias];
                aliases.Add((i, alias));
            }
            personIds[i] = Secrets.NewId(PublicationService.RecordIdLength);
            personNames[i] = name;
            Add(new PersonDocument { Name = name, AlternativeNames = alternative }, CreatedAt(), personIds[i]);
        }

        // Studios and tags have unique names.
        var studioIds = new string[shape.Studios];
        var studioNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < shape.Studios; i++)
        {
            string name;
            do
            {
                name = $"{Pick(random, Adjectives)} {Pick(random, Nouns)} {Pick(random, ["Pictures", "Films", "Media", "Productions", "Works", "Studios", "House", "Collective"])}";
            }
            while (!studioNames.Add(name));
            studioIds[i] = Secrets.NewId(PublicationService.RecordIdLength);
            Add(new StudioDocument { Name = name }, CreatedAt(), studioIds[i]);
        }
        var tagIds = new string[shape.Tags];
        var tagNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < shape.Tags; i++)
        {
            var name = i < TagWords.Length ? TagWords[i] : $"{Pick(random, TagWords)} {Pick(random, Nouns).ToLowerInvariant()}";
            while (!tagNames.Add(name))
            {
                name = $"{Pick(random, TagWords)} {Pick(random, Adjectives).ToLowerInvariant()} {Pick(random, Nouns).ToLowerInvariant()}";
            }
            tagIds[i] = Secrets.NewId(PublicationService.RecordIdLength);
            Add(new TagDocument { Name = name }, CreatedAt(), tagIds[i]);
        }

        // Videos: popular people, studios, and tags appear far more often than rare ones (a power-law spread).
        var videoIds = new string[shape.Videos];
        var videoTitles = new string[shape.Videos];
        var videoByHash = new Dictionary<string, string>(shape.Videos * 2, StringComparer.Ordinal);
        var hashMixer = (ulong)shape.Seed * 0x9E3779B97F4A7C15UL;
        ulong hashCounter = 0;
        for (var i = 0; i < shape.Videos; i++)
        {
            var title = $"{Pick(random, Adjectives)} {Pick(random, Nouns)} {Pick(random, Endings)}".TrimEnd();
            if (random.Next(4) == 0)
            {
                title += $" {random.Next(2, 40)}";
            }
            var alternative = random.Next(10) == 0 ? new[] { $"{Pick(random, Nouns)} of {Pick(random, Adjectives)} {Pick(random, Nouns)}" } : null;
            var creditCount = Skewed(random, 6) + (random.Next(10) == 0 ? 0 : 1);
            var credits = Enumerable.Range(0, creditCount)
                .Select(_ => Popular(random, shape.People)).Distinct()
                .Select((p, n) => new Credit(personIds[p], n == 0 && random.Next(12) == 0 ? "Director" : "Actor"))
                .ToList();
            var tags = Enumerable.Range(0, Skewed(random, 8)).Select(_ => tagIds[Popular(random, shape.Tags)]).Distinct().ToList();
            var createdAt = CreatedAt();
            var document = new VideoDocument
            {
                Title = title,
                AlternativeTitles = alternative,
                PublishedOn = random.Next(10) == 0 ? null : DateOnly.FromDateTime(createdAt.UtcDateTime.AddDays(-random.Next(0, 3650))).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                StudioIds = random.Next(20) == 0 ? null : [studioIds[Popular(random, shape.Studios)]],
                Credits = credits.Count == 0 ? null : credits,
                TagIds = tags.Count == 0 ? null : tags,
                Description = random.Next(3) == 0 ? $"A {title.ToLowerInvariant()} scene, generated for the load test." : null,
            };
            videoIds[i] = Secrets.NewId(PublicationService.RecordIdLength);
            videoTitles[i] = title;
            Add(document, createdAt, videoIds[i]);

            // About one video in ten has no file version; most have one, some two or three.
            var versionCount = random.Next(100) switch { < 10 => 0, < 72 => 1, < 94 => 2, _ => 3 };
            for (var v = 0; v < versionCount; v++)
            {
                var (width, height, label) = Resolutions[random.Next(Resolutions.Length)];
                var duration = Math.Round(300 + random.NextDouble() * 6900, 3);
                var version = new VideoVersionEntity
                {
                    VideoId = videoIds[i],
                    Id = Secrets.NewId(VersionService.VersionIdLength),
                    Label = versionCount > 1 ? label : null,
                    FileSize = (long)(duration * width * height / 400),
                    Width = width,
                    Height = height,
                    DurationSeconds = duration,
                    State = VersionStates.Published,
                    CreatedBy = authorId,
                    CreatedAt = createdAt,
                };
                versions.Add(version);
                // A bijective mix of a counter: distinct, well spread, and reproducible from the seed.
                var hash = Mix(hashMixer + ++hashCounter).ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
                videoByHash.Add(hash, videoIds[i]);
                associations.Add(new HashAssociationEntity
                {
                    Algorithm = "oshash",
                    Hash = hash,
                    VideoId = videoIds[i],
                    VersionId = version.Id,
                    State = AssociationStates.Live,
                    SuppliedBy = authorId,
                    SupplierRole = Role.Administrator,
                    CreatedAt = createdAt,
                });
            }
        }

        await using (var scope = services.CreateAsyncScope())
        {
            var model = scope.ServiceProvider.GetRequiredService<MetashareDbContext>().Model;
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await CopyAsync(connection, model, records, cancellationToken);
            await CopyAsync(connection, model, revisions, cancellationToken);
            await CopyAsync(connection, model, names, cancellationToken);
            await CopyAsync(connection, model, links, cancellationToken);
            await CopyAsync(connection, model, versions, cancellationToken);
            await CopyAsync(connection, model, associations, cancellationToken);
            // Autovacuum would analyze the new rows soon after a real import; do it now so plans reflect the catalog.
            await using var analyze = new NpgsqlCommand("ANALYZE", connection) { CommandTimeout = 600 };
            await analyze.ExecuteNonQueryAsync(cancellationToken);
        }

        return new GeneratedCatalog
        {
            VideoIds = videoIds,
            VideoTitles = videoTitles,
            PersonIds = personIds,
            PersonNames = personNames,
            PersonAliases = [.. aliases],
            StudioIds = studioIds,
            TagIds = tagIds,
            VideoByHash = videoByHash,
            Versions = versions.Count,
            Links = links.Count,
            Names = names.Count,
            Duration = started.Elapsed,
        };
    }

    private static T Pick<T>(Random random, IReadOnlyList<T> items) => items[random.Next(items.Count)];

    /// <summary>An index in [0, count) where low indexes are much more likely (popular records).</summary>
    private static int Popular(Random random, int count) => Math.Min(count - 1, (int)(count * Math.Pow(random.NextDouble(), 2.6)));

    /// <summary>A small count in [0, max] that is usually low.</summary>
    private static int Skewed(Random random, int max) => (int)Math.Floor((max + 1) * Math.Pow(random.NextDouble(), 1.8));

    private static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Binary COPY of entities into their table, with the columns and types of the EF Core model.</summary>
    private static async Task CopyAsync<T>(NpgsqlConnection connection, IModel model, IReadOnlyList<T> rows, CancellationToken cancellationToken)
        where T : class
    {
        var entity = model.FindEntityType(typeof(T)) ?? throw new InvalidOperationException($"{typeof(T).Name} is not mapped.");
        var table = entity.GetTableName()!;
        var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
        var columns = entity.GetProperties()
            .Where(p => p.GetColumnName(store) is not null && p.PropertyInfo is not null)
            .Where(p => p.GetValueGenerationStrategy() is not (NpgsqlValueGenerationStrategy.IdentityAlwaysColumn
                or NpgsqlValueGenerationStrategy.IdentityByDefaultColumn or NpgsqlValueGenerationStrategy.SerialColumn))
            .Select(p => (Property: p, Name: p.GetColumnName(store)!, Type: p.GetColumnType(), Converter: p.GetTypeMapping().Converter))
            .ToList();
        var columnList = string.Join(", ", columns.Select(c => $"\"{c.Name}\""));
        await using var importer = await connection.BeginBinaryImportAsync($"COPY \"{table}\" ({columnList}) FROM STDIN (FORMAT BINARY)", cancellationToken);
        // Completing the copy waits for PostgreSQL to check constraints and fill the indexes of every row. On a shared CI
        // runner that took longer than Npgsql's default 30 seconds for the 100,000-video catalog, like the ANALYZE below.
        importer.Timeout = TimeSpan.FromMinutes(10);
        foreach (var row in rows)
        {
            await importer.StartRowAsync(cancellationToken);
            foreach (var (property, _, type, converter) in columns)
            {
                var value = property.PropertyInfo!.GetValue(row);
                if (value is not null && converter is not null)
                {
                    value = converter.ConvertToProvider(value);
                }
                if (value is null)
                {
                    await importer.WriteNullAsync(cancellationToken);
                }
                else
                {
                    await importer.WriteAsync(value, type, cancellationToken);
                }
            }
        }
        await importer.CompleteAsync(cancellationToken);
    }
}
