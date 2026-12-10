using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using IPWho;

class TestMain
{
    static int pass = 0, fail = 0;
    static void Ok(bool c, string m)
    {
        if (c) { pass++; Console.WriteLine("  PASS " + m); }
        else   { fail++; Console.WriteLine("  FAIL " + m); }
    }

    static async Task<int> Main()
    {
        var key = Environment.GetEnvironmentVariable("IPWHO_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            Console.Error.WriteLine("Set IPWHO_API_KEY to run the live smoke example.");
            return 1;
        }
        using var c = new IpWhoClient(key);

        // 1. lookup
        var r = await c.LookupAsync("8.8.8.8");
        var d = r.Data;
        var gl = d?.GeoLocation;
        var cn = d?.Connection;
        Ok(d?.Ip == "8.8.8.8", "lookup ip == 8.8.8.8");
        Ok(gl?.Country == "United States", $"country == United States (got {gl?.Country})");
        Ok(cn?.AsnNumber == 15169, $"asn_number == 15169 (got {cn?.AsnNumber})");

        // 2. me
        var me = await c.MeAsync();
        Ok(me.Data != null && !string.IsNullOrEmpty(me.Data.Ip), $"me ip captured ({me.Data?.Ip})");

        // 3. bulk
        var b = await c.BulkAsync(new List<string> { "8.8.8.8", "1.1.1.1" });
        Ok(b.Count == 2 && b[0].Success && b[0].Data?.GeoLocation?.Country != null,
            $"bulk returns 2 with location data for the first row (got {b.Count})");

        // 4. bad key
        try
        {
            using var invalid = new IpWhoClient("sk.invalid_test_key");
            await invalid.LookupAsync("8.8.8.8");
            Ok(false, "bad key should raise");
        }
        catch (IpWhoException e) when (e.StatusCode == 401)
        {
            Ok(true, "bad key rejected with HTTP 401");
        }

        Console.WriteLine($"\nCSHARP RESULT: {pass} passed, {fail} failed");
        return fail > 0 ? 1 : 0;
    }
}
