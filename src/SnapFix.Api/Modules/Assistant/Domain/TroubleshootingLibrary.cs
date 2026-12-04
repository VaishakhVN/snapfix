namespace SnapFix.Api.Modules.Assistant.Domain;

/// <param name="Id">Stable: it is stored and referred to.</param>
/// <param name="Text">Shown to the customer as it is.</param>
public sealed record TroubleshootingStep(string Id, string Text);

/// <param name="Id">Stable: it is stored and referred to.</param>
/// <param name="Category">The kind of device.</param>
/// <param name="Name">For the model to choose by.</param>
/// <param name="Steps">In the order to try them.</param>
public sealed record TroubleshootingSymptom(string Id, string Category, string Name, IReadOnlyList<TroubleshootingStep> Steps);

/// <summary>
/// The platform's curated first steps, and the only ones the assistant can relay. A step never opens a device, never puts
/// anything into it, never loses data and never has to do with a battery, liquid, heat or smoke. Change <see cref="Version"/>
/// with the content.
/// </summary>
public static class TroubleshootingLibrary
{
    public const int Version = 1;

    public static IReadOnlyList<TroubleshootingSymptom> Symptoms { get; } =
    [
        new("phone.slow", "phone", "Slow or freezing",
        [
            new("phone.slow.restart", "Restart the phone and see whether it still happens."),
            new("phone.slow.apps", "Close apps that you are not using."),
            new("phone.slow.storage", "In the settings, check whether the storage is almost full."),
        ]),
        new("phone.no-sound", "phone", "No sound",
        [
            new("phone.no-sound.volume", "Turn the media volume up and check that silent mode is off."),
            new("phone.no-sound.bluetooth", "Turn Bluetooth off, in case the sound goes to another device."),
            new("phone.no-sound.restart", "Restart the phone and try again."),
        ]),
        new("phone.no-wifi", "phone", "Wi-Fi does not connect",
        [
            new("phone.no-wifi.airplane", "Check that airplane mode is off."),
            new("phone.no-wifi.toggle", "Turn Wi-Fi off and on again."),
            new("phone.no-wifi.other", "Check whether another device connects to the same network."),
        ]),
        new("laptop.slow", "laptop", "Slow or freezing",
        [
            new("laptop.slow.restart", "Save your work, then restart the laptop."),
            new("laptop.slow.apps", "Close programs and browser tabs that you are not using."),
        ]),
        new("laptop.no-external-display", "laptop", "External screen shows nothing",
        [
            new("laptop.no-external-display.cable", "With everything dry and undamaged, check that the screen's cable is plugged in at both ends."),
            new("laptop.no-external-display.input", "Check that the screen is on and set to the right input."),
        ]),
        new("console.no-picture", "console", "No picture",
        [
            new("console.no-picture.cable", "With everything dry and undamaged, check that the video cable is plugged in at both ends."),
            new("console.no-picture.input", "Check that the TV is set to the right input."),
        ]),
    ];

    private static readonly Dictionary<string, TroubleshootingSymptom> SymptomsById = Symptoms.ToDictionary(s => s.Id);

    public static TroubleshootingSymptom? Find(string symptomId) => SymptomsById.GetValueOrDefault(symptomId);

    public static IReadOnlyList<TroubleshootingSymptom> In(string category) => [.. Symptoms.Where(s => s.Category == category)];
}
