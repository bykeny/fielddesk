using System.Security.Cryptography;
using System.Text;
using FieldDesk.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace FieldDesk.Api.Features.Seeding;

/// <summary>Applies migrations and inserts the seed rows that are missing. Existing rows are never changed.</summary>
public class DatabaseSeeder(FieldDeskDbContext db, ILogger<DatabaseSeeder> logger)
{
    public async Task SeedAsync(string devicesPath, string casesPath, CancellationToken cancellationToken = default)
    {
        var data = await SeedData.LoadAsync(devicesPath, casesPath, cancellationToken);

        await db.Database.MigrateAsync(cancellationToken);

        var models = await AddMissingModelsAsync(data.DeviceFile, cancellationToken);
        var devices = await AddMissingDevicesAsync(data.DeviceFile, models, cancellationToken);
        var skippedCases = await AddMissingTicketsAsync(data, devices, cancellationToken);

        // One SaveChanges is one transaction, so a failure leaves nothing half-loaded.
        var rows = await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation(
            "Seeding finished. Rows added: {Rows}. Cases skipped because they have no customer email: {SkippedCases}",
            rows, skippedCases);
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

    private async Task<Dictionary<string, Device>> AddMissingDevicesAsync(
        DeviceFile file, Dictionary<string, DeviceModel> models, CancellationToken cancellationToken)
    {
        // Load the model too, because tickets copy it from the device.
        var devices = await db.Devices.Include(d => d.DeviceModel)
            .ToDictionaryAsync(d => d.Serial, cancellationToken);
        foreach (var seed in file.Devices.Where(d => !devices.ContainsKey(d.Serial)))
        {
            var device = new Device
            {
                Serial = seed.Serial,
                Label = seed.Label,
                DeviceModel = models[seed.DeviceModel],
                FirmwareVersion = seed.FirmwareVersion,
                BatteryPercent = seed.BatteryPercent,
                LastErrorCode = seed.LastErrorCode,
                // Npgsql only writes UTC values to timestamptz columns.
                LastSeenAt = seed.LastSeenAt?.ToUniversalTime(),
                SimulatedStatus = seed.Status.GetRawText()
            };
            db.Devices.Add(device);
            devices.Add(device.Serial, device);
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
