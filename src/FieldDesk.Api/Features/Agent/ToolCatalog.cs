using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Agent;

/// <summary>What the model is told about the tools. AgentTools runs them.</summary>
public static class ToolCatalog
{
    public const string SearchManuals = nameof(SearchManuals);
    public const string GetDeviceStatus = nameof(GetDeviceStatus);
    public const string ResetDevice = nameof(ResetDevice);
    public const string SubmitDraft = nameof(SubmitDraft);
    public const string AskCustomer = nameof(AskCustomer);
    public const string Escalate = nameof(Escalate);

    // The same values as evals/case.schema.json. A test compares them.
    public static readonly string[] Categories =
        ["power", "connectivity", "gnss", "sensor", "installation", "data_sync", "other"];
    public static readonly string[] Urgencies = ["low", "normal", "high"];

    private static readonly AITool[] WithoutModel =
    [
        Declare(AskCustomer, "Finish by saving a question to the customer. A human checks it first.",
            WithTriage(("question", Text("The complete message to the customer.")))),
        Declare(Escalate, "Finish by handing the ticket to a human specialist.",
            WithTriage(("reason", Text("Why a specialist is needed, and what is known so far."))))
    ];

    private static readonly AITool[] WithModel =
    [
        Declare(SearchManuals, "Finds up to 5 manual sections for the device model of this ticket.",
            ("query", Text("Error codes, symptoms or firmware version to look for."))),
        Declare(SubmitDraft, "Finish by saving a reply to the customer. A human checks it first.",
            WithTriage(
                ("body", Text("The complete reply to the customer.")),
                ("source_keys", new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["minItems"] = 1,
                    ["description"] = "The source_key of every manual section that the reply uses."
                }))),
        .. WithoutModel
    ];

    private static readonly AITool[] WithDevice =
    [
        Declare(GetDeviceStatus,
            "Returns the firmware, battery, last error, last contact and operating status of the device of this ticket."),
        Declare(ResetDevice,
            "Proposes a remote reset of the device of this ticket, which deletes its unsent data. A human decides. "
            + "Call GetDeviceStatus first.",
            WithTriage(("reason", Text("Why every condition for a reset is met.")))),
        .. WithModel
    ];

    private static readonly AITool[] WithDeviceButNoReset = [.. WithDevice.Where(t => t.Name != ResetDevice)];

    /// <summary>The manual needs a device model. The status and a reset need the device itself.</summary>
    /// <param name="canReset">False once a human has decided, because a run has at most one proposal.</param>
    public static IList<AITool> For(bool hasDevice, bool hasModel, bool canReset = true) =>
        hasDevice ? canReset ? WithDevice : WithDeviceButNoReset : hasModel ? WithModel : WithoutModel;

    /// <summary>These end the run. ResetDevice only pauses it.</summary>
    public static bool IsFinal(string name) => name is SubmitDraft or AskCustomer or Escalate;

    private static AIFunctionDeclaration Declare(
        string name, string description, params (string Name, JsonObject Schema)[] arguments) =>
        AIFunctionFactory.CreateDeclaration(name, description, JsonSerializer.SerializeToElement(new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(arguments.Select(a => KeyValuePair.Create(a.Name, (JsonNode?)a.Schema))),
            ["required"] = new JsonArray([.. arguments.Select(a => (JsonNode)a.Name)])
        }));

    private static (string, JsonObject)[] WithTriage(params (string, JsonObject)[] arguments) =>
        [.. arguments, ("category", OneOf(Categories)), ("urgency", OneOf(Urgencies))];

    private static JsonObject Text(string description) =>
        new() { ["type"] = "string", ["description"] = description };

    private static JsonObject OneOf(string[] values) =>
        new() { ["type"] = "string", ["enum"] = new JsonArray([.. values.Select(v => (JsonNode)v)]) };
}
