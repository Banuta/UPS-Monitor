namespace UpsMonitor.Core.Hid;

/// <summary>
/// Portable parser for a raw USB HID report descriptor (what Linux exposes in sysfs as <c>report_descriptor</c>).
/// Gives what Windows gets from HidP_GetCaps / HidP_GetValueCaps: the top-level usage, the report lengths and,
/// for every main item, where each value sits in its report.
/// </summary>
public sealed class HidReportDescriptor
{
    public enum ReportKind { Input, Output, Feature }

    /// <summary>One main item (Input/Output/Feature) as declared in the descriptor.</summary>
    /// <param name="BitOffset">Offset of the first element in the report data, after the report-ID byte (if any).</param>
    /// <param name="Usages">(page, usage) per element; for arrays, the list of selectable usages.</param>
    /// <param name="Collections">Enclosing collections (page, usage), innermost first.</param>
    public sealed record Field(
        ReportKind Kind,
        byte ReportId,
        int BitOffset,
        int BitSize,
        int Count,
        bool IsConstant,
        bool IsVariable,
        int LogicalMin,
        int LogicalMax,
        int UnitExponent,
        uint Unit,
        IReadOnlyList<(ushort Page, ushort Usage)> Usages,
        IReadOnlyList<(ushort Page, ushort Usage)> Collections)
    {
        /// <summary>Usage of element <paramref name="index"/> (the last usage repeats, as the HID spec says).</summary>
        public (ushort Page, ushort Usage)? UsageAt(int index) =>
            Usages.Count == 0 ? null : Usages[Math.Min(index, Usages.Count - 1)];

        public bool IsSigned => LogicalMin < 0;

        /// <summary>Windows reports a 1-bit variable with logical range 0..1 as a "button" (an on/off flag).</summary>
        public bool IsFlag => BitSize == 1 && IsVariable;
    }

    public ushort UsagePage { get; private set; }
    public ushort Usage { get; private set; }
    public bool UsesReportIds { get; private set; }
    public List<Field> Fields { get; } = [];

    private readonly Dictionary<(ReportKind, byte), int> _bits = [];

    /// <summary>Report byte length as Windows reports it: the longest report of that kind + 1 byte for the report ID (0 if none).</summary>
    public int ReportLength(ReportKind kind)
    {
        var max = _bits.Where(kv => kv.Key.Item1 == kind).Select(kv => kv.Value).DefaultIfEmpty(-1).Max();
        return max < 0 ? 0 : (max + 7) / 8 + 1;
    }

    /// <summary>Length of one specific report, including the report-ID byte.</summary>
    public int ReportLength(ReportKind kind, byte reportId) =>
        _bits.TryGetValue((kind, reportId), out var bits) ? (bits + 7) / 8 + 1 : 0;

    private sealed record Globals(ushort Page, int LogicalMin, int LogicalMax, int UnitExponent, uint Unit, int ReportSize, int ReportCount, byte ReportId);

    public static HidReportDescriptor Parse(ReadOnlySpan<byte> data)
    {
        var d = new HidReportDescriptor();
        var g = new Globals(0, 0, 0, 0, 0, 0, 0, 0);
        var stack = new Stack<Globals>();
        var usages = new List<(ushort, ushort)>();
        uint? usageMin = null, usageMax = null;
        var collections = new List<(ushort, ushort)>();   // outermost first
        var topLevelSet = false;

        var i = 0;
        while (i < data.Length)
        {
            var prefix = data[i];
            if (prefix == 0xFE)   // long item: skip
            {
                if (i + 2 >= data.Length) break;
                i += 3 + data[i + 1];
                continue;
            }
            var size = (prefix & 3) == 3 ? 4 : prefix & 3;
            var type = (prefix >> 2) & 3;
            var tag = (prefix >> 4) & 0xF;
            if (i + 1 + size > data.Length) break;
            uint u = 0;
            for (var k = 0; k < size; k++) u |= (uint)data[i + 1 + k] << (8 * k);
            var s = size switch { 1 => (int)(sbyte)u, 2 => (int)(short)u, _ => (int)u };
            i += 1 + size;

            switch (type)
            {
                case 0:   // main
                    var expanded = ExpandUsages(usages, usageMin, usageMax, g.Page);
                    switch (tag)
                    {
                        case 0x8 or 0x9 or 0xB:
                            var kind = tag switch { 0x8 => ReportKind.Input, 0x9 => ReportKind.Output, _ => ReportKind.Feature };
                            var key = (kind, g.ReportId);
                            d._bits.TryGetValue(key, out var offset);
                            var chain = Enumerable.Reverse(collections).ToList();
                            d.Fields.Add(new Field(kind, g.ReportId, offset, g.ReportSize, g.ReportCount,
                                (u & 1) != 0, (u & 2) != 0, g.LogicalMin, g.LogicalMax, g.UnitExponent, g.Unit, expanded, chain));
                            d._bits[key] = offset + g.ReportSize * g.ReportCount;
                            break;
                        case 0xA:   // collection
                            var cu = expanded.Count > 0 ? expanded[0] : (g.Page, (ushort)0);
                            if (collections.Count == 0 && !topLevelSet)
                            {
                                d.UsagePage = cu.Item1;
                                d.Usage = cu.Item2;
                                topLevelSet = true;
                            }
                            collections.Add(cu);
                            break;
                        case 0xC:   // end collection
                            if (collections.Count > 0) collections.RemoveAt(collections.Count - 1);
                            break;
                    }
                    usages.Clear();
                    usageMin = usageMax = null;
                    break;

                case 1:   // global
                    g = tag switch
                    {
                        0x0 => g with { Page = (ushort)u },
                        0x1 => g with { LogicalMin = s },
                        // Logical maximum is unsigned when the minimum is not negative (e.g. 0..255 written as 0xFF).
                        0x2 => g with { LogicalMax = g.LogicalMin >= 0 ? (int)u : s },
                        0x5 => g with { UnitExponent = UnitExponentOf(u, size) },
                        0x6 => g with { Unit = u },
                        0x7 => g with { ReportSize = (int)u },
                        0x8 => g with { ReportId = (byte)u },
                        0x9 => g with { ReportCount = (int)u },
                        _ => g,
                    };
                    if (tag == 0x8) d.UsesReportIds = true;
                    if (tag == 0xA) stack.Push(g);
                    if (tag == 0xB && stack.Count > 0) g = stack.Pop();
                    break;

                case 2:   // local
                    switch (tag)
                    {
                        case 0x0: usages.Add(Extended(u, size, g.Page)); break;
                        case 0x1: usageMin = size == 4 ? u : (uint)g.Page << 16 | u; break;
                        case 0x2: usageMax = size == 4 ? u : (uint)g.Page << 16 | u; break;
                    }
                    break;
            }
        }
        return d;
    }

    /// <summary>The spec defines a 4-bit two's complement nibble; some devices write a full signed byte instead.</summary>
    internal static int UnitExponentOf(uint raw, int size)
    {
        if (raw <= 0xF) return raw > 7 ? (int)raw - 16 : (int)raw;
        return size == 1 ? (sbyte)(byte)raw : (int)raw;
    }

    private static (ushort, ushort) Extended(uint u, int size, ushort page) =>
        size == 4 ? ((ushort)(u >> 16), (ushort)u) : (page, (ushort)u);

    private static List<(ushort, ushort)> ExpandUsages(List<(ushort, ushort)> usages, uint? min, uint? max, ushort page)
    {
        var list = new List<(ushort, ushort)>(usages);
        if (min is { } a && max is { } b && b >= a && b - a < 4096)
        {
            for (var x = a; x <= b; x++) list.Add(((ushort)(x >> 16), (ushort)x));
        }
        return list;
    }

    /// <summary>Reads element <paramref name="index"/> of a field from a report that starts with its report-ID byte.</summary>
    public static long? ReadElement(Field f, ReadOnlySpan<byte> report, int index = 0)
    {
        var bit = f.BitOffset + index * f.BitSize + 8;   // + report-ID byte
        if (f.BitSize is <= 0 or > 32 || bit + f.BitSize > report.Length * 8) return null;
        ulong v = 0;
        for (var b = 0; b < f.BitSize; b++)
        {
            var pos = bit + b;
            if ((report[pos >> 3] & (1 << (pos & 7))) != 0) v |= 1UL << b;
        }
        if (f.IsSigned && f.BitSize < 64 && (v & (1UL << (f.BitSize - 1))) != 0)
            return (long)v - (1L << f.BitSize);
        return (long)v;
    }
}
