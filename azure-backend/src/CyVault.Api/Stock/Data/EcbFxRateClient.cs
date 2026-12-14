using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Stock.Data;

/// <summary>
/// The ECB's euro foreign exchange reference rates: one small, free XML file a day, no key
/// (about 30 currencies, published around 16:00 CET on TARGET working days).
/// </summary>
public sealed class EcbFxRateClient(HttpClient http) : IFxRateSource
{
    public static readonly Uri DailyUrl = new("https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml");

    /// <summary>The file is about 2 KB; anything far larger isn't it.</summary>
    public const int MaxResponseBytes = 256 * 1024;

    public async Task<FxRates> GetLatestAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(DailyUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new FxRateException($"The ECB rates returned HTTP {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength > MaxResponseBytes)
                throw new FxRateException("The ECB rates file is unexpectedly large.");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var limited = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (limited.Length + read > MaxResponseBytes) throw new FxRateException("The ECB rates file is unexpectedly large.");
                limited.Write(buffer, 0, read);
            }
            limited.Position = 0;
            return Parse(limited);
        }
        catch (HttpRequestException e)
        {
            throw new FxRateException("The ECB rates couldn't be fetched.", e);
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new FxRateException("The ECB rates request timed out.", e);
        }
    }

    /// <summary>
    /// Reads the ECB file: the Cube with a <c>time</c> attribute, and its children's <c>currency</c>
    /// and <c>rate</c>. Elements are matched by local name, so the namespaces don't matter. No DTDs.
    /// </summary>
    /// <exception cref="FxRateException">Not the ECB format, or no usable rate.</exception>
    public static FxRates Parse(Stream xml)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader);
        }
        catch (XmlException e)
        {
            throw new FxRateException("The ECB rates aren't valid XML.", e);
        }

        var day = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "Cube" && e.Attribute("time") is not null)
            ?? throw new FxRateException("The ECB rates have no dated Cube.");
        if (!DateOnly.TryParseExact(day.Attribute("time")!.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new FxRateException($"The ECB rates' date \"{day.Attribute("time")!.Value}\" isn't yyyy-MM-dd.");

        var rates = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var cube in day.Elements().Where(e => e.Name.LocalName == "Cube"))
        {
            var currency = cube.Attribute("currency")?.Value.Trim();
            if (currency is not { Length: 3 } || !currency.All(char.IsAsciiLetterUpper)) continue;
            if (double.TryParse(cube.Attribute("rate")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var rate)
                && double.IsFinite(rate) && rate > 0)
            {
                rates[currency] = rate;
            }
        }
        if (!rates.ContainsKey(FxRates.Dollar))
            throw new FxRateException("The ECB rates have no USD rate.");
        return new FxRates(date, rates);
    }
}
