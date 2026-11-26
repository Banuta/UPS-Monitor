using System.Text;
using System.Text.Json;
using UpsMonitor.Core.Hid;
using UpsMonitor.Core.Transport;

namespace UpsMonitor.Core.Detection;

/// <summary>
/// Collects what is needed to add support for an unrecognized UPS later, and saves it as a JSON file.
/// Everything is read-only: device identity, HID report layout, and the replies to the safe string queries.
/// Nothing is written to the device and no driver is installed.
/// </summary>
public static class DiagnosticReport
{
    public sealed record HidField(string ReportType, int ReportId, string UsagePage, string Usage, string Collection, int BitSize, int Count, int LogicalMin, int LogicalMax, bool IsButton);

    public sealed record StringReply(string Index, string Meaning, bool Ok, string? Text, string? Hex);

    public sealed record Report
    {
        public string Tool { get; init; } = $"UPS Monitor {typeof(DiagnosticReport).Assembly.GetName().Version}";
        public DateTimeOffset Time { get; init; } = DateTimeOffset.Now;
        public string Os { get; init; } = Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " x64" : " x86");
        public required string VidPid { get; init; }
        public required string InstanceId { get; init; }
        public required string InterfacePath { get; init; }
        public string? Manufacturer { get; init; }
        public string? Product { get; init; }
        public string? SerialNumber { get; init; }
        public string? DeviceVersion { get; init; }
        public required string UsagePage { get; init; }
        public required string Usage { get; init; }
        public int InputReportLength { get; init; }
        public int OutputReportLength { get; init; }
        public int FeatureReportLength { get; init; }
        public bool IsUpsCandidate { get; init; }
        public string? KnownVendor { get; init; }
        public IReadOnlyList<string> ProtocolAttempts { get; init; } = [];
        public IReadOnlyList<StringReply> StringQueries { get; init; } = [];
        public IReadOnlyList<HidField> HidLayout { get; init; } = [];
        public string? CollectionError { get; init; }
        public string HowToUse { get; init; } =
            "Trimite acest fișier echipei care întreține aplicația. Conține doar identitatea dispozitivului și răspunsurile la interogări de citire; " +
            "nu conține date personale. Pe baza lui se adaugă un profil în ups_models.json (vezi docs/ADAUGARE_MODELE.md).";
    }

    private static readonly (int Index, string Meaning)[] SafeStrings =
    [
        (0x01, "string 1 (de obicei producător)"),
        (0x02, "string 2 (de obicei produs)"),
        (0x03, "string 3 – la cipurile Megatec-USB = Q1 (stare)"),
        (0x0C, "string 12 – la cipurile Megatec-USB = I (producător/model)"),
        (0x0D, "string 13 – la cipurile Megatec-USB = F (valori nominale)"),
    ];

    public static Report Collect(HidDeviceInfo d, IReadOnlyList<string> attempts)
    {
        var strings = new List<StringReply>();
        var layout = new List<HidField>();
        string? error = null;
        try
        {
            // Access 0: identity/descriptor queries only, never read or write reports.
            using var handle = Native.CreateFile(d.Path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
            if (handle.IsInvalid) throw new IOException($"CreateFile a eșuat (eroare {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");

            if (AutoDetector.IsCandidate(d))
            {
                foreach (var (index, meaning) in SafeStrings)
                {
                    var buffer = new byte[StringDescriptorTransport.BufferBytes];
                    var ok = Native.HidD_GetIndexedString(handle, index, buffer, buffer.Length);
                    var text = ok ? StringDescriptorTransport.Decode(buffer) : null;
                    var hex = ok ? Convert.ToHexString(buffer, 0, Math.Min(buffer.Length, Math.Max(2, (text?.Length ?? 0) * 2 + 2))) : null;
                    strings.Add(new StringReply($"0x{index:X2}", meaning, ok, text, hex));
                }
            }

            if (Native.HidD_GetPreparsedData(handle, out var pp))
            {
                try { layout.AddRange(DescribeLayout(pp)); }
                finally { Native.HidD_FreePreparsedData(pp); }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        return new Report
        {
            VidPid = d.VidPid,
            InstanceId = d.InstanceId,
            InterfacePath = d.Path,
            Manufacturer = d.Manufacturer,
            Product = d.Product,
            SerialNumber = d.SerialNumber,
            DeviceVersion = d.VersionNumber == 0 ? null : $"0x{d.VersionNumber:X4}",
            UsagePage = $"0x{d.UsagePage:X4}",
            Usage = $"0x{d.Usage:X4}",
            InputReportLength = d.InputReportLength,
            OutputReportLength = d.OutputReportLength,
            FeatureReportLength = d.FeatureReportLength,
            IsUpsCandidate = AutoDetector.IsCandidate(d),
            KnownVendor = DeviceScanner.UpsVendors.GetValueOrDefault(d.VendorId),
            ProtocolAttempts = attempts,
            StringQueries = strings,
            HidLayout = layout,
            CollectionError = error,
        };
    }

    private static IEnumerable<HidField> DescribeLayout(IntPtr pp)
    {
        Native.HidP_GetCaps(pp, out var caps);
        uint nodeCount = caps.NumberLinkCollectionNodes;
        var nodes = new Native.HIDP_LINK_COLLECTION_NODE[Math.Max(1, (int)nodeCount)];
        if (nodeCount > 0) Native.HidP_GetLinkCollectionNodes(nodes, ref nodeCount, pp);
        string Coll(ushort lc) => lc < nodes.Length ? $"0x{nodes[lc].LinkUsagePage:X2}:0x{nodes[lc].LinkUsage:X2}" : "?";

        foreach (var type in new[] { Native.HIDP_REPORT_TYPE.Input, Native.HIDP_REPORT_TYPE.Output, Native.HIDP_REPORT_TYPE.Feature })
        {
            var vcount = type switch
            {
                Native.HIDP_REPORT_TYPE.Input => caps.NumberInputValueCaps,
                Native.HIDP_REPORT_TYPE.Output => caps.NumberOutputValueCaps,
                _ => caps.NumberFeatureValueCaps,
            };
            if (vcount > 0)
            {
                var vc = new Native.HIDP_VALUE_CAPS[vcount];
                Native.HidP_GetValueCaps(type, vc, ref vcount, pp);
                for (var i = 0; i < vcount; i++)
                    yield return new HidField(type.ToString(), vc[i].ReportID, $"0x{vc[i].UsagePage:X2}",
                        vc[i].IsRange ? $"0x{vc[i].UsageMin:X2}-0x{vc[i].UsageMax:X2}" : $"0x{vc[i].UsageMin:X2}",
                        Coll(vc[i].LinkCollection), vc[i].BitSize, vc[i].ReportCount, vc[i].LogicalMin, vc[i].LogicalMax, false);
            }
            var bcount = type switch
            {
                Native.HIDP_REPORT_TYPE.Input => caps.NumberInputButtonCaps,
                Native.HIDP_REPORT_TYPE.Output => caps.NumberOutputButtonCaps,
                _ => caps.NumberFeatureButtonCaps,
            };
            if (bcount > 0)
            {
                var bc = new Native.HIDP_BUTTON_CAPS[bcount];
                Native.HidP_GetButtonCaps(type, bc, ref bcount, pp);
                for (var i = 0; i < bcount; i++)
                    yield return new HidField(type.ToString(), bc[i].ReportID, $"0x{bc[i].UsagePage:X2}",
                        bc[i].IsRange ? $"0x{bc[i].UsageMin:X2}-0x{bc[i].UsageMax:X2}" : $"0x{bc[i].UsageMin:X2}",
                        Coll(bc[i].LinkCollection), 1, bc[i].ReportCount, 0, 1, true);
            }
        }
    }

    /// <summary>Writes the report to {dir}\unknown-VID-PID-yyyyMMdd-HHmmss.json and returns the path (null on failure).</summary>
    public static string? Save(Report report, string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var name = $"unknown-{report.VidPid.Replace(':', '-')}-{report.Time:yyyyMMdd-HHmmss}.json";
            var path = Path.Combine(directory, name);
            File.WriteAllText(path, JsonSerializer.Serialize(report, Profiles.ProfileCatalog.JsonOptions), Encoding.UTF8);
            return path;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
