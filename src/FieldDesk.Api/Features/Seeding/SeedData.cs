using System.Text.Json;
using System.Text.Json.Serialization;

namespace FieldDesk.Api.Features.Seeding;

/// <summary>A problem with the seed input that the user can fix. The message is shown without a stack trace.</summary>
public class SeedException(string message) : Exception(message);

public record DeviceFile(DateTimeOffset AsOf, List<SeedDeviceModel> DeviceModels, List<SeedDevice> Devices);

public record SeedDeviceModel(string Code, string Name);

public record SeedDevice(
    string Serial,
    string DeviceModel,
    string Label,
    string FirmwareVersion,
    int? BatteryPercent,
    string? LastErrorCode,
    DateTimeOffset? LastSeenAt,
    JsonElement Status);

/// <summary>
/// The id, input and smoke flag of a case. The labelled answers must never be loaded, so they have no property here.
/// </summary>
public record SeedCase(string Id, SeedCaseInput Input, bool Smoke = false);

/// <summary>The email is optional in evals/case.schema.json. A case without one is not an inbox ticket.</summary>
public record SeedCaseInput(string Subject, string Body, string? DeviceSerial, string? CustomerEmail = null);

/// <summary>The contents of both seed files, checked before anything touches the database.</summary>
public record SeedData(DeviceFile DeviceFile, List<SeedCase> Cases)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        // Report a missing or null field here instead of failing later in the database.
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static async Task<SeedData> LoadAsync(
        string devicesPath, string casesPath, CancellationToken cancellationToken)
    {
        var deviceFile = await ReadAsync<DeviceFile>(devicesPath, cancellationToken);
        var cases = await ReadAsync<List<SeedCase>>(casesPath, cancellationToken);

        var modelCodes = deviceFile.DeviceModels.Select(m => m.Code).ToHashSet();
        foreach (var device in deviceFile.Devices.Where(d => !modelCodes.Contains(d.DeviceModel)))
        {
            throw new SeedException($"Device '{device.Serial}' has unknown device model '{device.DeviceModel}'.");
        }

        var serials = deviceFile.Devices.Select(d => d.Serial).ToHashSet();
        foreach (var seedCase in cases.Where(c => c.Input.DeviceSerial is { } serial && !serials.Contains(serial)))
        {
            throw new SeedException(
                $"Case '{seedCase.Id}' has unknown device serial '{seedCase.Input.DeviceSerial}'.");
        }

        return new SeedData(deviceFile, cases);
    }

    public static async Task<T> ReadAsync<T>(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new SeedException($"Seed file not found: {path}");
        }

        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, cancellationToken)
                ?? throw new SeedException($"Seed file is empty: {path}");
        }
        catch (JsonException exception)
        {
            throw new SeedException($"Seed file is not valid: {path}. {exception.Message}");
        }
    }
}
