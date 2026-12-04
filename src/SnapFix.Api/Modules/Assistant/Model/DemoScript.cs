using System.Text.Json;
using SnapFix.Api.Modules.Assistant.Domain;

namespace SnapFix.Api.Modules.Assistant.Model;

/// <summary>
/// The fake model's script for the simulator: device, problem, library steps, services, times, request. It knows only what a
/// model would, and goes through the same tools, templates and checks. What it does not recognize goes to staff.
/// </summary>
internal static class DemoScript
{
    private const int TimesOffered = 3;

    public static AssistantModelOutput Next(AssistantModelRequest request)
    {
        var last = request.Messages[^1].Text ?? "";
        if (Has(last, "person") || Has(last, "human"))
        {
            return new AssistantModelOutput.HandOff();
        }

        var asked = request.Messages.LastOrDefault(m => m.Role == AssistantRole.Shop)?.Text;
        return asked switch
        {
            null => Say("ask-device"),
            _ when Has(last, "hello") => Say("ask-device"), // starts again, for example after staff resumed it
            _ when Has(asked, "Which device is it?") => Note(request, "Device", last, () => Say("ask-problem")),
            _ when Has(asked, "What is the problem") => Note(request, "Symptoms", last, () => Troubleshoot(request, last)),
            _ when Has(asked, "Did that help?") && !Has(last, "yes") => ListServices(request),
            _ when Has(asked, "see other times?") && !Has(last, "no") => ListServices(request),
            _ when Has(asked, "The shop lists these services") => OfferTimes(request, last),
            _ when Has(asked, "Which one would you like to request?") => RequestTime(request, asked, last),
            _ => new AssistantModelOutput.HandOff(),
        };
    }

    private static AssistantModelOutput Note(AssistantModelRequest request, string field, string value, Func<AssistantModelOutput> then) =>
        request.Results.Any(r => r.Call.Name == "record_intake")
            ? then()
            : Call(request, "record_intake", ("field", field), ("value", value));

    private static AssistantModelOutput Troubleshoot(AssistantModelRequest request, string problem)
    {
        var device = request.Messages
            .SkipWhile(m => m.Role != AssistantRole.Shop || !Has(m.Text ?? "", "Which device is it?"))
            .FirstOrDefault(m => m.Role == AssistantRole.Customer)?.Text ?? "";
        var category = Has(device, "laptop") ? "laptop" : Has(device, "console") ? "console" : "phone";
        if (Find(request, "troubleshooting") is not { } found)
        {
            return request.Results.Any(r => r.Call.Name == "list_services")
                ? ListServices(request)
                : Call(request, "troubleshooting", ("category", category));
        }

        var symptom = found.FirstOrDefault(s => s.GetProperty("id").GetString()!.Split('.')[1] switch
        {
            "slow" => Has(problem, "slow") || Has(problem, "freez"),
            "no-sound" => Has(problem, "sound"),
            "no-wifi" => Has(problem, "wifi") || Has(problem, "wi-fi"),
            _ => false,
        });
        if (symptom.ValueKind == JsonValueKind.Undefined)
        {
            return ListServices(request);
        }

        return Say("troubleshooting",
        [
            new(ReferenceKind.Symptom, symptom.GetProperty("id").GetString()!),
            .. symptom.GetProperty("steps").EnumerateArray()
                .Select(s => new AssistantReference(ReferenceKind.Step, s.GetProperty("id").GetString()!)),
        ]);
    }

    private static AssistantModelOutput ListServices(AssistantModelRequest request) =>
        Find(request, "list_services") switch
        {
            null => Call(request, "list_services"),
            { Count: 0 } => new AssistantModelOutput.HandOff(),
            var services => Say("services",
                [.. services.Take(8).Select(s => new AssistantReference(ReferenceKind.Service, s.GetProperty("id").GetString()!))]),
        };

    private static AssistantModelOutput OfferTimes(AssistantModelRequest request, string last)
    {
        if (Find(request, "list_services") is not { } services)
        {
            return Call(request, "list_services");
        }

        var service = services.FirstOrDefault(s => Has(last, s.GetProperty("name").GetString()!));
        if (service.ValueKind == JsonValueKind.Undefined)
        {
            return Say("ask-service");
        }

        var id = service.GetProperty("id").GetString()!;
        return Find(request, "find_times") switch
        {
            null => Call(request, "find_times", ("serviceId", id)),
            { Count: 0 } => new AssistantModelOutput.HandOff(),
            var times => Say("offer-times",
            [
                new(ReferenceKind.Service, id),
                new(ReferenceKind.Estimate, id),
                .. times.Take(TimesOffered)
                    .Select(t => new AssistantReference(ReferenceKind.Slot, t.GetProperty("offerId").GetString()!)),
            ]),
        };
    }

    /// <summary>The customer answers with a number of the list that was presented.</summary>
    private static AssistantModelOutput RequestTime(AssistantModelRequest request, string presented, string last)
    {
        if (Find(request, "offered_times") is not { } offered)
        {
            return Call(request, "offered_times");
        }

        if (Find(request, "list_services") is not { } services)
        {
            return Call(request, "list_services");
        }

        var number = last.FirstOrDefault(char.IsAsciiDigit);
        var line = presented.Split('\n').FirstOrDefault(l => number != '\0' && l.StartsWith($"{number}. ", StringComparison.Ordinal));

        // Two services can have the same times, so it has to be one of the service that was presented with them.
        var presentedIds = services
            .Where(s => presented.Split('\n').Contains(s.GetProperty("name").GetString()))
            .Select(s => s.GetProperty("id").GetString());
        var chosen = offered.FirstOrDefault(t => line is not null && line[3..] == t.GetProperty("time").GetString()
            && presentedIds.Contains(t.GetProperty("serviceId").GetString()));
        if (chosen.ValueKind == JsonValueKind.Undefined)
        {
            return Say("ask-other-time");
        }

        var (serviceId, offerId) = (chosen.GetProperty("serviceId").GetString()!, chosen.GetProperty("offerId").GetString()!);
        return request.Results.Any(r => r.Call.Name == "request_time")
            ? Say("awaiting-staff", [new(ReferenceKind.Service, serviceId), new(ReferenceKind.PendingRequest, offerId)])
            : Call(request, "request_time", ("serviceId", serviceId), ("offerId", offerId));
    }

    /// <summary>What the tool answered, if it was called.</summary>
    private static List<JsonElement>? Find(AssistantModelRequest request, string tool) =>
        request.Results.FirstOrDefault(r => r.Call.Name == tool) is { } result
            ? [.. JsonSerializer.Deserialize<JsonElement>(result.Json).EnumerateArray()]
            : null;

    private static bool Has(string text, string part) => text.Contains(part, StringComparison.OrdinalIgnoreCase);

    /// <summary>One call per round, with an ID that is new in the attempt.</summary>
    private static AssistantModelOutput.CallTools Call(
        AssistantModelRequest request, string name, params (string Name, string Value)[] arguments) =>
        new([new ToolCall($"demo-{request.Rounds.Count}", name, arguments.ToDictionary(a => a.Name, a => a.Value))]);

    private static AssistantModelOutput.Reply Say(string template, params AssistantReference[] references) =>
        new(new AssistantReply(template, references));
}
