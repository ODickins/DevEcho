using System.Globalization;
using System.Text.Json.Nodes;
using Bogus;
using Scriban.Runtime;

namespace DevEcho.Server.Processing.Processors;

public sealed class FakeFieldSetting
{
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = "person.fullName";
}

public sealed class FakeDataSettings
{
    public string Locale { get; set; } = "en_GB";
    public string? Seed { get; set; }
    public string? SaveAs { get; set; } = "fake";

    /// <summary>"one" saves one record; "list" saves an array of records.</summary>
    public string Shape { get; set; } = "one";

    /// <summary>"fixed" uses Count; "range" picks a count between Min and Max (seeded, so stable for the same seed).</summary>
    public string CountMode { get; set; } = "fixed";
    public int Count { get; set; } = 5;
    public int Min { get; set; } = 1;
    public int Max { get; set; } = 10;
    public List<FakeFieldSetting> Values { get; set; } = [];
}

/// <summary>Generates realistic names, emails, phone numbers and ids into vars.</summary>
public sealed class FakeDataProcessor(ScribanRenderer renderer) : Processor<FakeDataSettings>
{
    public const string TypeName = "fake-data";

    /// <summary>Upper bound on list length, so a typo can't build a million records.</summary>
    public const int MaxRecords = 1000;

    public override string Type => TypeName;
    public override string Name => "Fake data";
    public override string Category => ProcessorCategories.Data;
    public override string Description => "Generates realistic test data with Bogus: people, addresses, vehicles (VIN), finance, internet, system and more.";

    public override IReadOnlyList<ProcessorField> Fields { get; } =
    [
        Field.Select("locale", "Language and country", ["en_GB=English (UK)", "en_US=English (US)", "de=German", "fr=French", "es=Spanish", "it=Italian", "nl=Dutch"]),
        Field.ScribanLine("seed", "Same data for", "", "Optional Scriban, e.g. {{ request.route.id }}: the same value always gives the same data. Empty: new data every time."),
        Field.SaveAs("fake", "One record: read it as vars.<name>.<field>. A list: loop over it with {{ for item in vars.<name> }}…{{ end }}, or write it out with {{ to_json vars.<name> }}."),
        Field.Select("shape", "Make", ["one=One record", "list=A list of records"]),
        Field.Select("countMode", "How many", ["fixed=A fixed number", "range=A random number between min and max"], visibleWhen: "shape=list"),
        Field.Number("count", "Number of records", 5, 0, 1000, visibleWhen: "shape=list&countMode=fixed"),
        Field.Number("min", "At least", 1, 0, 1000, visibleWhen: "shape=list&countMode=range"),
        Field.Number("max", "At most", 10, 0, 1000, "With Same data for set, the same seed always gives the same number of records.", "shape=list&countMode=range"),
        new("values", "Values", ProcessorFieldKinds.Rows,
            new JsonArray(
                new JsonObject { ["name"] = "name", ["kind"] = "person.fullName" },
                new JsonObject { ["name"] = "email", ["kind"] = "internet.email" },
                new JsonObject { ["name"] = "phone", ["kind"] = "phone.phoneNumber" }),
            null,
            Columns:
            [
                Field.Text("name", "Field", ""),
                new("kind", "Kind", ProcessorFieldKinds.GroupedSelect, JsonValue.Create("person.fullName"), null,
                    [.. FakeData.Catalogue.Select(g => g.Key)],
                    OptionLabels: [.. FakeData.Catalogue.Select(g => $"{g.GroupLabel} › {g.Label}")]),
            ]),
    ];

    protected override Task ExecuteAsync(ProcessorContext context, FakeDataSettings settings, CancellationToken cancellationToken)
    {
        var faker = new Faker(FakeData.Locale(settings.Locale));
        if (!string.IsNullOrWhiteSpace(settings.Seed))
        {
            var seed = renderer.Render(settings.Seed, context);
            faker.Random = new Randomizer(StableHash(seed));
        }

        var fields = settings.Values.Where(v => !string.IsNullOrWhiteSpace(v.Name)).ToList();
        ScriptObject Record()
        {
            var record = new ScriptObject();
            foreach (var field in fields)
            {
                record[field.Name.Trim()] = FakeData.Generate(faker, field.Kind);
            }

            return record;
        }

        var target = string.IsNullOrWhiteSpace(settings.SaveAs) ? "" : $" in vars.{settings.SaveAs.Trim()}";
        if (settings.Shape == "list")
        {
            var count = settings.CountMode == "range"
                ? faker.Random.Int(Math.Clamp(Math.Min(settings.Min, settings.Max), 0, MaxRecords), Math.Clamp(Math.Max(settings.Min, settings.Max), 0, MaxRecords))
                : Math.Clamp(settings.Count, 0, MaxRecords);
            var list = new ScriptArray();
            for (var i = 0; i < count; i++)
            {
                list.Add(Record());
            }

            ProcessorResults.Save(context, settings.SaveAs, list);
            context.StepNote = $"Made a list of {count} record(s){target}";
            return Task.CompletedTask;
        }

        var values = Record();
        ProcessorResults.Save(context, settings.SaveAs, values);
        context.StepNote = $"Made {values.Count} value(s){target}";
        return Task.CompletedTask;
    }

    private static int StableHash(string text)
    {
        unchecked
        {
            var hash = (int)2166136261;
            foreach (var c in text)
            {
                hash = (hash ^ c) * 16777619;
            }

            return hash;
        }
    }
}

/// <summary>
/// Realistic fake values from Bogus, shared by the Fake data processor and the fake.* template helpers.
/// The catalogue is every Bogus dataset method that needs no arguments, grouped by dataset (Vehicle, System, ...),
/// so new Bogus generators show up without code changes. Keys look like "vehicle.vin".
/// </summary>
public static class FakeData
{
    public sealed record Generator(string Key, string Group, string GroupLabel, string Label, string TemplateName, Func<Faker, object?> Make);

    /// <summary>Known datasets in the order the picker shows them: (key, label, Faker property). Any other dataset Bogus adds later is appended.</summary>
    private static readonly (string Key, string Label, string Property)[] KnownGroups =
    [
        ("person", "Person", "Name"),
        ("address", "Address", "Address"),
        ("phone", "Phone", "Phone"),
        ("internet", "Internet", "Internet"),
        ("company", "Company", "Company"),
        ("commerce", "Commerce", "Commerce"),
        ("finance", "Finance", "Finance"),
        ("vehicle", "Vehicle", "Vehicle"),
        ("date", "Date", "Date"),
        ("lorem", "Text (lorem)", "Lorem"),
        ("system", "System", "System"),
        ("database", "Database", "Database"),
        ("hacker", "Hacker", "Hacker"),
        ("music", "Music", "Music"),
        ("images", "Images", "Image"),
        ("review", "Reviews", "Rant"),
        ("random", "Random", "Random"),
    ];

    private static readonly HashSet<string> Acronyms = new(StringComparer.OrdinalIgnoreCase)
    {
        "Vin", "Iban", "Bic", "Ip", "Ipv4", "Ipv6", "Mac", "Url", "Uuid", "Guid", "Utc", "Isbn", "Ean8", "Ean13", "Cvv",
        "Ach", "Mime", "Ssn", "Ein", "Sem", "Ver", "Ipv6Address", "Iso", "Https", "Http",
    };

    public static readonly IReadOnlyList<Generator> Catalogue = BuildCatalogue();

    private static readonly Dictionary<string, Generator> ByKey = Catalogue.ToDictionary(g => g.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Kinds saved before the catalogue existed, mapped to their new keys.</summary>
    private static readonly Dictionary<string, string> Legacy = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fullName"] = "person.fullName", ["firstName"] = "person.firstName", ["lastName"] = "person.lastName",
        ["email"] = "internet.email", ["phone"] = "phone.phoneNumber", ["username"] = "internet.userName",
        ["uuid"] = "random.uuid", ["company"] = "company.companyName", ["street"] = "address.streetAddress",
        ["city"] = "address.city", ["postcode"] = "address.zipCode", ["country"] = "address.country",
        ["iban"] = "finance.iban", ["ipv4"] = "internet.ip", ["url"] = "internet.url", ["datePast"] = "date.past",
        ["dateFuture"] = "date.future", ["word"] = "lorem.word", ["sentence"] = "lorem.sentence", ["paragraph"] = "lorem.paragraph",
    };

    public static string Locale(string? locale) => locale is "en_GB" or "en_US" or "de" or "fr" or "es" or "it" or "nl" ? locale : "en_GB";

    /// <summary>True for a catalogue key, a kind saved before the catalogue existed, or number / price.</summary>
    public static bool IsKnownKind(string kind) => kind is "number" or "price" || ByKey.ContainsKey(kind) || Legacy.ContainsKey(kind);

    public static object? Generate(Faker f, string kind)
    {
        switch (kind)
        {
            case "number": return f.Random.Int(1, 1000);
            case "price": return Math.Round(f.Random.Decimal(1, 500), 2);
        }

        var key = Legacy.TryGetValue(kind, out var mapped) ? mapped : kind;
        return ByKey.TryGetValue(key, out var generator) ? generator.Make(f) : f.Name.FullName();
    }

    /// <summary>The fake.* object templates see: fake.vehicle.vin, fake.person.first_name, plus shortcuts such as fake.name.</summary>
    public static ScriptObject CreateTemplateObject()
    {
        var faker = new Faker("en_GB");
        var obj = new ScriptObject();
        foreach (var group in Catalogue.GroupBy(g => g.Group))
        {
            var groupObject = new ScriptObject();
            foreach (var generator in group)
            {
                var make = generator.Make;
                groupObject.Import(generator.TemplateName, new Func<object?>(() => make(faker)));
            }

            obj[group.Key] = groupObject;
        }

        // Shortcuts from the first version. phone and company are groups now (fake.phone.phone_number).
        foreach (var (name, kind) in new[]
                 {
                     ("name", "person.fullName"), ("first_name", "person.firstName"), ("last_name", "person.lastName"),
                     ("email", "internet.email"), ("username", "internet.userName"), ("uuid", "random.uuid"),
                     ("street", "address.streetAddress"), ("city", "address.city"), ("postcode", "address.zipCode"),
                     ("country", "address.country"), ("iban", "finance.iban"), ("ipv4", "internet.ip"), ("url", "internet.url"),
                     ("number", "number"), ("price", "price"), ("date_past", "date.past"), ("date_future", "date.future"),
                     ("word", "lorem.word"), ("sentence", "lorem.sentence"), ("paragraph", "lorem.paragraph"),
                 })
        {
            var k = kind;
            obj.Import(name, new Func<object?>(() => Generate(faker, k)));
        }

        obj.Import("between", new Func<int, int, int>((min, max) => faker.Random.Int(min, max)));
        obj.Import("pick", new Func<IEnumerable<object?>, object?>(items => faker.PickRandom(items.ToList())));
        return obj;
    }

    private static List<Generator> BuildCatalogue()
    {
        // Every public Faker property that is a Bogus dataset becomes a group, so new datasets appear on their own.
        var datasets = typeof(Faker).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && (typeof(Bogus.DataSet).IsAssignableFrom(p.PropertyType) || p.PropertyType == typeof(Randomizer)))
            .Select(p => p.Name)
            .ToHashSet();
        var groups = KnownGroups.Where(g => datasets.Contains(g.Property)).ToList();
        groups.AddRange(datasets.Except(KnownGroups.Select(g => g.Property)).Order()
            .Select(name => (name.ToLowerInvariant(), Humanize(name), name)));

        var list = new List<Generator>();
        foreach (var (groupKey, groupLabel, property) in groups)
        {
            var prop = typeof(Faker).GetProperty(property);
            if (prop is null)
            {
                continue;
            }

            var methods = prop.PropertyType
                .GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName && !m.IsGenericMethodDefinition && IsUsefulReturn(m.ReturnType)
                            && m.GetParameters().All(p => p.IsOptional) && m.GetCustomAttributes(typeof(ObsoleteAttribute), true).Length == 0)
                .GroupBy(m => m.Name)
                .Select(g => g.OrderBy(m => m.GetParameters().Length).First())
                .OrderBy(m => m.Name, StringComparer.Ordinal);

            foreach (var method in methods)
            {
                var m = method;
                var args = m.GetParameters().Select(_ => Type.Missing).ToArray();
                var camel = char.ToLowerInvariant(m.Name[0]) + m.Name[1..];
                list.Add(new Generator($"{groupKey}.{camel}", groupKey, groupLabel, Humanize(m.Name), ToSnake(m.Name), faker =>
                {
                    try
                    {
                        var dataset = prop.GetValue(faker);
                        return ToValue(m.Invoke(dataset, System.Reflection.BindingFlags.OptionalParamBinding, null, args, CultureInfo.InvariantCulture));
                    }
                    catch (Exception)
                    {
                        return null; // Some generators have no data for some locales.
                    }
                }));
            }
        }

        return list;
    }

    private static bool IsUsefulReturn(Type type) =>
        type == typeof(string) || type == typeof(bool) || type == typeof(Guid) || type == typeof(DateTime) || type == typeof(DateTimeOffset)
        || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(decimal) || type == typeof(double) || type == typeof(float)
        || type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(uint)
        || type == typeof(ulong) || type == typeof(char) || type == typeof(string[]) || type.IsEnum;

    private static object? ToValue(object? value) => value switch
    {
        DateTime d => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        Guid g => g.ToString(),
        char c => c.ToString(),
        Enum e => e.ToString(),
        string[] items => new ScriptArray(items),
        _ => value,
    };

    private static string Humanize(string name)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(name, "[A-Z]?[a-z]+|[A-Z]+(?![a-z])|[0-9]+")
            .Select(w => Acronyms.Contains(w.Value) ? w.Value.ToUpperInvariant() : w.Value.ToLowerInvariant())
            .ToList();
        if (words.Count == 0)
        {
            return name;
        }

        var text = string.Join(' ', words);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static string ToSnake(string key) =>
        string.Concat(key.Select((c, i) => char.IsUpper(c) && i > 0 ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));
}
