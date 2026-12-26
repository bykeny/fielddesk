using System.Security.Cryptography;
using System.Text;
using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Knowledge;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Pgvector;

namespace FieldDesk.Api.Features.Seeding;

/// <summary>
/// Applies migrations and inserts the seed rows that are missing. Existing rows are never changed, with two exceptions:
/// a manual whose content hash changed gets new chunks, and devices are restored if the caller asks for it.
/// </summary>
public class DatabaseSeeder(
    FieldDeskDbContext db,
    IEmbeddingGenerator<string, Embedding<float>> generator,
    EmbeddingOptions embeddingOptions,
    ILogger<DatabaseSeeder> logger)
{
    /// <param name="resetDevices">Also sets existing devices back to the values in the devices file.</param>
    public async Task SeedAsync(
        string devicesPath, string casesPath, string manualsPath, bool resetDevices = false,
        CancellationToken cancellationToken = default)
    {
        var data = await SeedData.LoadAsync(devicesPath, casesPath, cancellationToken);
        var manuals = await LoadManualsAsync(manualsPath, data.DeviceFile, cancellationToken);

        // Nothing is written before this line, so every problem with the input leaves the database as it was.
        await db.Database.MigrateAsync(cancellationToken);

        // One transaction, so a failure leaves nothing half-loaded. SaveChanges alone does not cover ExecuteDelete.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var models = await AddMissingModelsAsync(data.DeviceFile, cancellationToken);
        var devices = await AddOrRestoreDevicesAsync(data.DeviceFile, models, resetDevices, cancellationToken);
        var loadedManuals = await AddOrReplaceManualsAsync(manuals, models, cancellationToken);
        var skippedCases = await AddMissingTicketsAsync(data, devices, cancellationToken);

        var rows = await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation(
            "Seeding finished. Rows written: {Rows}. Manuals added or replaced: {LoadedManuals}. "
            + "Cases skipped because they have no customer email: {SkippedCases}",
            rows, loadedManuals, skippedCases);
        if (resetDevices)
        {
            logger.LogInformation("All {Count} devices have their original values again", data.DeviceFile.Devices.Count);
        }
    }

    private sealed record ManualWithVectors(LoadedManual Manual, string ContentHash, List<Vector> Vectors);

    private async Task<List<ManualWithVectors>> LoadManualsAsync(
        string manualsPath, DeviceFile file, CancellationToken cancellationToken)
    {
        var modelCodes = file.DeviceModels.Select(m => m.Code).ToHashSet();
        var result = new List<ManualWithVectors>();
        foreach (var manual in await ManualLibrary.LoadAsync(manualsPath, cancellationToken))
        {
            var entry = manual.Entry;
            if (!modelCodes.Contains(entry.DeviceModel))
            {
                throw new SeedException($"Manual '{entry.File}' has unknown device model '{entry.DeviceModel}'.");
            }

            var embeddings = await generator.GenerateAsync(
                manual.Sections.Select(EmbeddingText.ForSection), cancellationToken: cancellationToken);
            result.Add(new ManualWithVectors(
                manual,
                ManualChunker.ComputeContentHash(
                    entry, manual.Text, embeddingOptions.Model, embeddingOptions.Dimensions),
                embeddings.Select(e => new Vector(e.Vector)).ToList()));
        }

        return result;
    }

    /// <summary>Returns the number of manuals that were new or changed.</summary>
    private async Task<int> AddOrReplaceManualsAsync(
        List<ManualWithVectors> manuals, Dictionary<string, DeviceModel> models, CancellationToken cancellationToken)
    {
        var existing = await db.Manuals.ToDictionaryAsync(m => m.SourcePath, cancellationToken);
        var changed = 0;
        foreach (var (loaded, contentHash, vectors) in manuals)
        {
            var entry = loaded.Entry;
            if (existing.TryGetValue(entry.File, out var manual))
            {
                if (manual.ContentHash == contentHash)
                {
                    continue;
                }

                await db.ManualChunks.Where(c => c.ManualId == manual.Id).ExecuteDeleteAsync(cancellationToken);
                manual.ContentHash = contentHash;
                manual.Title = entry.Title;
            }
            else
            {
                // The path from the manifest, because full paths differ between Docker and a local run.
                manual = new Manual { SourcePath = entry.File, ContentHash = contentHash, Title = entry.Title };
                db.Manuals.Add(manual);
            }

            manual.DeviceModel = models[entry.DeviceModel];
            manual.Kind = entry.Kind;
            db.ManualChunks.AddRange(loaded.Sections.Zip(vectors, (section, vector) => new ManualChunk
            {
                Manual = manual,
                DeviceModel = manual.DeviceModel,
                Ordinal = section.Ordinal,
                SourceKey = section.SourceKey,
                Heading = section.Heading,
                Content = section.Content,
                ErrorCodes = section.ErrorCodes,
                Embedding = vector
            }));
            changed++;
        }

        return changed;
    }

    private async Task<Dictionary<string, DeviceModel>> AddMissingModelsAsync(
        DeviceFile file, CancellationToken cancellationToken)
    {
        var models = await db.DeviceModels.ToDictionaryAsync(m => m.Code, cancellationToken);
        foreach (var seed in file.DeviceModels.Where(m => !models.ContainsKey(m.Code)))
        {
            var model = new DeviceModel { Code = seed.Code, Name = seed.Name };
            db.DeviceModels.Add(model);
            models.Add(model.Code, model);
        }

        return models;
    }

    private async Task<Dictionary<string, Device>> AddOrRestoreDevicesAsync(
        DeviceFile file, Dictionary<string, DeviceModel> models, bool restore, CancellationToken cancellationToken)
    {
        // Load the model too, because tickets copy it from the device.
        var devices = await db.Devices.Include(d => d.DeviceModel)
            .ToDictionaryAsync(d => d.Serial, cancellationToken);
        foreach (var seed in file.Devices)
        {
            if (!devices.TryGetValue(seed.Serial, out var device))
            {
                device = new Device { Serial = seed.Serial, Label = seed.Label, FirmwareVersion = seed.FirmwareVersion };
                db.Devices.Add(device);
                devices.Add(device.Serial, device);
            }
            else if (!restore)
            {
                continue;
            }

            device.Label = seed.Label;
            device.DeviceModel = models[seed.DeviceModel];
            device.FirmwareVersion = seed.FirmwareVersion;
            device.BatteryPercent = seed.BatteryPercent;
            device.LastErrorCode = seed.LastErrorCode;
            // Npgsql only writes UTC values to timestamptz columns.
            device.LastSeenAt = seed.LastSeenAt?.ToUniversalTime();
            device.SimulatedStatus = seed.Status.GetRawText();
        }

        return devices;
    }

    /// <summary>Returns the number of cases skipped because they have no customer email.</summary>
    private async Task<int> AddMissingTicketsAsync(
        SeedData data, Dictionary<string, Device> devices, CancellationToken cancellationToken)
    {
        var ticketIds = data.Cases.Select(c => CreateId("ticket", c.Id)).ToList();
        var existingIds = await db.Tickets.Where(t => ticketIds.Contains(t.Id))
            .Select(t => t.Id).ToHashSetAsync(cancellationToken);

        var skippedCases = 0;
        foreach (var (index, seedCase) in data.Cases.Index())
        {
            var input = seedCase.Input;
            if (input.CustomerEmail is null)
            {
                skippedCases++;
                continue;
            }

            if (existingIds.Contains(ticketIds[index]))
            {
                continue;
            }

            var device = input.DeviceSerial is null ? null : devices[input.DeviceSerial];
            // One minute apart, so the inbox order is always the same.
            var createdAt = data.DeviceFile.AsOf.ToUniversalTime().AddMinutes(-(index + 1));

            var ticket = new Ticket
            {
                Id = ticketIds[index],
                Subject = input.Subject,
                CustomerEmail = input.CustomerEmail,
                Device = device,
                DeviceModel = device?.DeviceModel,
                Status = TicketStatus.New,
                CreatedAt = createdAt
            };
            ticket.Messages.Add(new TicketMessage
            {
                Id = CreateId("message", seedCase.Id),
                Author = MessageAuthor.Customer,
                Status = MessageStatus.Received,
                Body = input.Body,
                CreatedAt = createdAt
            });
            db.Tickets.Add(ticket);
        }

        return skippedCases;
    }

    /// <summary>The same case always gets the same ID. The case id itself is not stored, because it hints at the answer.</summary>
    private static Guid CreateId(string kind, string caseId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}:{caseId}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}
