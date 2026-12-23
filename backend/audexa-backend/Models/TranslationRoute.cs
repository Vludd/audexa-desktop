namespace audexa_backend.Models;

/// <summary>
/// Fixed physical output route for one translation language / Transmitter.
/// This stores configuration only; Transmitter itself is not remotely controlled by Audexa.
/// </summary>
public class TranslationRoute
{
    public Guid Id { get; set; }

    public Guid AudioConfigurationId { get; set; }

    public AudioConfiguration AudioConfiguration { get; set; } = null!;

    /// <summary>ISO 639-1 language code: ru, kk or en.</summary>
    public string LanguageCode { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string TransmitterName { get; set; } = string.Empty;

    /// <summary>Informational RF channel configured on the physical Transmitter.</summary>
    public string? RfChannel { get; set; }

    /// <summary>ASIO output identifier connected to the transmitter input.</summary>
    public string OutputId { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;
}
