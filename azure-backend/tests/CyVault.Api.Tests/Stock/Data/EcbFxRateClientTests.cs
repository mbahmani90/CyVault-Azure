using System.Net;
using System.Text;
using CyVault.Api.Stock.Data;
using CyVault.Api.Stock.Domain;
using CyVault.Api.Tests.Fakes;

namespace CyVault.Api.Tests.Stock.Data;

/// <summary>The ECB rates client against a fixed sample and a fake HTTP handler: no network.</summary>
public sealed class EcbFxRateClientTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    // The shape of https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml, shortened.
    private const string Sample =
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <gesmes:Envelope xmlns:gesmes="http://www.gesmes.org/xml/2002-08-01" xmlns="http://www.ecb.int/vocabulary/2002-08-01/eurofxref">
          <gesmes:subject>Reference rates</gesmes:subject>
          <gesmes:Sender>
            <gesmes:name>European Central Bank</gesmes:name>
          </gesmes:Sender>
          <Cube>
            <Cube time='2026-12-11'>
              <Cube currency='USD' rate='1.0812'/>
              <Cube currency='JPY' rate='162.35'/>
              <Cube currency='GBP' rate='0.8321'/>
              <Cube currency='CHF' rate='0.9402'/>
              <Cube currency='bad' rate='1'/>
              <Cube currency='SEK' rate='n/a'/>
            </Cube>
          </Cube>
        </gesmes:Envelope>
        """;

    private static EcbFxRateClient Client(Func<HttpRequestMessage, int, HttpResponseMessage> respond, out FakeHttpHandler handler)
    {
        handler = new FakeHttpHandler(respond);
        return new EcbFxRateClient(new HttpClient(handler));
    }

    private static HttpResponseMessage Xml(string xml, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(xml, Encoding.UTF8, "text/xml") };

    [Fact]
    public async Task The_sample_reads_as_the_dated_rates_skipping_what_isnt_a_rate()
    {
        var client = Client((_, _) => Xml(Sample), out var handler);

        var rates = await client.GetLatestAsync(None);

        Assert.Equal(EcbFxRateClient.DailyUrl, handler.Requests.Single().RequestUri);
        Assert.Equal(new DateOnly(2026, 12, 11), rates.Date);
        Assert.Equal(["CHF", "GBP", "JPY", "USD"], rates.PerEuro.Keys.Order());
        Assert.Equal(1.0812, rates.PerEuro["USD"]);
        Assert.Equal(0.8321, rates.PerEuro["GBP"]);
    }

    [Fact]
    public void Usd_per_unit_is_direct_for_eur_and_crossed_through_the_euro_for_the_others()
    {
        var rates = EcbFxRateClient.Parse(new MemoryStream(Encoding.UTF8.GetBytes(Sample)));

        Assert.Equal(1, rates.UsdPerUnit("USD"));
        Assert.Equal(1.0812, rates.UsdPerUnit("EUR"));
        Assert.Equal(1.0812 / 0.8321, rates.UsdPerUnit("GBP")!.Value, 12);
        Assert.Null(rates.UsdPerUnit("AED"));
        Assert.Null(rates.UsdPerUnit("SEK"));
    }

    [Theory]
    [InlineData("not xml at all")]
    [InlineData("<Envelope><Cube><Cube currency='USD' rate='1.08'/></Cube></Envelope>")]
    [InlineData("<Envelope><Cube><Cube time='2026-12-11'><Cube currency='GBP' rate='0.83'/></Cube></Cube></Envelope>")]
    [InlineData("<Envelope><Cube><Cube time='11/12/2026'><Cube currency='USD' rate='1.08'/></Cube></Cube></Envelope>")]
    [InlineData("<!DOCTYPE x [<!ENTITY e 'USD'>]><Envelope><Cube><Cube time='2026-12-11'><Cube currency='&e;' rate='1.08'/></Cube></Cube></Envelope>")]
    public async Task Anything_but_the_ecb_format_is_a_rate_error(string body)
    {
        var client = Client((_, _) => Xml(body), out _);

        await Assert.ThrowsAsync<FxRateException>(() => client.GetLatestAsync(None));
    }

    [Fact]
    public async Task An_http_or_network_failure_is_a_rate_error()
    {
        var failing = Client((_, _) => Xml("", HttpStatusCode.ServiceUnavailable), out _);
        var offline = Client((_, _) => throw new HttpRequestException("no route"), out _);

        var status = await Assert.ThrowsAsync<FxRateException>(() => failing.GetLatestAsync(None));
        Assert.Contains("503", status.Message);
        await Assert.ThrowsAsync<FxRateException>(() => offline.GetLatestAsync(None));
    }

    [Fact]
    public async Task An_oversized_reply_is_refused()
    {
        var client = Client((_, _) => Xml(new string(' ', EcbFxRateClient.MaxResponseBytes + 1) + Sample), out _);

        await Assert.ThrowsAsync<FxRateException>(() => client.GetLatestAsync(None));
    }
}
