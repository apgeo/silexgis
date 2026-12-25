// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.Text;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// Writes a small survey file from numbers given in code — a survey nobody measured.
///
/// <para>
/// One of the two compiled line-plot formats has a writer in the library that reads it, which the
/// Therion file below goes through; the other has none, so the few items an invented survey needs
/// are written here by hand. Two things use
/// it and must not drift apart: the demonstration data, which needs a survey that is no real
/// cave's and therefore cannot ship one somebody surveyed, and the tests, where every number in
/// a fixture is then stated by the test that uses it instead of read off a file opened in another
/// tool. It writes; reading the file back is the ordinary reader's job, as for an uploaded one.
/// </para>
/// </summary>
public static class InventedSurveyFile
{
    /// <summary>
    /// A station of an invented survey: its label and where it is, in metres. <c>Entrance</c>
    /// marks the station as a way in, which is what a depth is measured from when nobody names
    /// another station for it.
    /// </summary>
    public readonly record struct Station(string Name, double X, double Y, double Z, bool Entrance = false);

    /// <summary>
    /// A leg of an invented survey, between two positions; <c>Splay</c> marks a shot at the wall,
    /// and <c>Date</c> is the day it is said to have been surveyed — a Survex file carries one, a
    /// Therion file has nowhere to put it. <c>Surface</c> marks a leg walked over the ground, and
    /// <c>Duplicate</c> a passage surveyed a second time.
    /// </summary>
    public readonly record struct Leg(
        (double X, double Y, double Z) From, (double X, double Y, double Z) To, bool Splay = false, DateOnly? Date = null,
        bool Surface = false, bool Duplicate = false);

    /// <summary>
    /// One cross-section of a passage, in metres, with a negative number where nothing was measured.
    /// </summary>
    public readonly record struct CrossSection(string Station, double Left, double Right, double Up, double Down);

    /// <summary>
    /// A Survex image file of the current format version holding exactly what it is given: legs,
    /// then stations, then runs of cross-sections.
    ///
    /// <para>
    /// The legs are written first, while the label the format carries from item to item is still
    /// empty, so that no leg picks up a station's name as the survey it belongs to. The file names
    /// no coordinate system, which makes it one in plain metres about its own zero.
    /// </para>
    /// </summary>
    public static byte[] Survex3d(
        IReadOnlyList<Station> stations, IReadOnlyList<Leg> legs, IReadOnlyList<CrossSection[]> passages)
    {
        using var file = new MemoryStream();
        file.Write("Survex 3D Image File\nv8\nInvented survey\n@0\n"u8);
        file.WriteByte(0x00); // file-wide flags: a plan-view model
        file.WriteByte(0x00); // the first style item, which sets the ordinary style

        // The date the legs that follow were surveyed on: none until one is said, then each leg's
        // own, said again only where it changes — as the format carries it from leg to leg.
        DateOnly? dated = null;
        foreach (var leg in legs)
        {
            if (leg.Date != dated)
            {
                if (leg.Date is { } day)
                {
                    file.WriteByte(0x11); // one day
                    Days(file, day);
                }
                else
                {
                    file.WriteByte(0x10); // no date
                }

                dated = leg.Date;
            }

            file.WriteByte(0x0f); // move
            Point(file, leg.From);

            // A leg that leaves the label alone (0x20), carrying its flags in the low bits.
            file.WriteByte((byte)(0x40 | 0x20 | (leg.Surface ? 0x01 : 0x00) | (leg.Duplicate ? 0x02 : 0x00) | (leg.Splay ? 0x04 : 0x00)));
            Point(file, leg.To);
        }

        var label = 0;
        foreach (var station in stations)
        {
            // A station, underground, and a way in where it is said to be one.
            file.WriteByte((byte)(0x80 | 0x02 | (station.Entrance ? 0x04 : 0x00)));
            label = Relabel(file, label, station.Name);
            Point(file, (station.X, station.Y, station.Z));
        }

        foreach (var passage in passages)
        {
            for (var i = 0; i < passage.Length; i++)
            {
                // A cross-section in 16-bit centimetres; the low bit ends the passage.
                file.WriteByte((byte)(0x30 | (i == passage.Length - 1 ? 0x01 : 0x00)));
                label = Relabel(file, label, passage[i].Station);
                Centimetres16(file, passage[i].Left);
                Centimetres16(file, passage[i].Right);
                Centimetres16(file, passage[i].Up);
                Centimetres16(file, passage[i].Down);
            }
        }

        file.WriteByte(0x00); // stop
        return file.ToArray();
    }

    /// <summary>
    /// A compiled Therion (loch) file holding exactly the stations and legs it is given, written by
    /// the survey library's own writer for the format.
    ///
    /// <para>
    /// The format joins a leg to stations by number rather than by position, so each end of a leg
    /// must stand on one of the stations given; a leg that ends anywhere else is refused rather
    /// than given a nameless station of its own. Names are written whole and belong to no survey,
    /// which keeps a dotted name the name the reading stores. Coordinates are plain metres about
    /// the file's own zero: the format has no field naming a coordinate system.
    /// </para>
    /// </summary>
    public static byte[] Lox(IReadOnlyList<Station> stations, IReadOnlyList<Leg> legs)
    {
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(legs);

        // The format's own bits for a way in and for the kinds of a leg; the reader maps them back
        // to the shared flags.
        const uint loxEntranceBit = 2;
        const uint loxSurfaceBit = 1;
        const uint loxDuplicateBit = 2;
        const uint loxSplayBit = 16;

        var ids = new Dictionary<(double X, double Y, double Z), uint>();
        var written = new List<CaveStation>(stations.Count);
        for (var i = 0; i < stations.Count; i++)
        {
            var station = stations[i];
            var id = (uint)(i + 1);
            ids[(station.X, station.Y, station.Z)] = id;
            written.Add(new CaveStation
            {
                Id = id,
                Name = station.Name,
                Position = new CaveVector3(station.X, station.Y, station.Z),
                Flags = station.Entrance ? CaveStationFlags.Entrance : CaveStationFlags.None,
                RawFlags = station.Entrance ? loxEntranceBit : 0,
            });
        }

        uint StationAt((double X, double Y, double Z) at) =>
            ids.TryGetValue(at, out var id)
                ? id
                : throw new ArgumentException($"A leg ends at {at}, where none of the stations given stands.", nameof(legs));

        var shots = legs
            .Select(leg => new CaveShot
            {
                FromStationId = StationAt(leg.From),
                ToStationId = StationAt(leg.To),
                Flags = (leg.Surface ? CaveShotFlags.Surface : CaveShotFlags.None)
                    | (leg.Duplicate ? CaveShotFlags.Duplicate : CaveShotFlags.None)
                    | (leg.Splay ? CaveShotFlags.Splay : CaveShotFlags.None),
                RawFlags = (leg.Surface ? loxSurfaceBit : 0) | (leg.Duplicate ? loxDuplicateBit : 0) | (leg.Splay ? loxSplayBit : 0),
            })
            .ToList();

        return LoxWriter.Write(new CaveModel
        {
            SourceFormat = CaveSourceFormat.Lox,
            Stations = written,
            Shots = shots,
        });
    }

    /// <summary>
    /// Replaces the whole carried label with <paramref name="name"/>, in the long form of the
    /// format's label patch: a zero byte, how many bytes to drop, how many to add, and the bytes.
    /// </summary>
    private static int Relabel(MemoryStream file, int carried, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        file.WriteByte(0x00);
        file.WriteByte((byte)carried);
        file.WriteByte((byte)bytes.Length);
        file.Write(bytes);
        return bytes.Length;
    }

    /// <summary>The day a Survex file counts its dates from.</summary>
    private static readonly DateOnly FirstDay = new(1900, 1, 1);

    private static void Point(MemoryStream file, (double X, double Y, double Z) point)
    {
        Span<byte> bytes = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, (int)Math.Round(point.X * 100));
        BinaryPrimitives.WriteInt32LittleEndian(bytes[4..], (int)Math.Round(point.Y * 100));
        BinaryPrimitives.WriteInt32LittleEndian(bytes[8..], (int)Math.Round(point.Z * 100));
        file.Write(bytes);
    }

    /// <summary>A day as the format counts it: days since the first of January 1900, in 16 bits.</summary>
    private static void Days(MemoryStream file, DateOnly day)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, checked((ushort)(day.DayNumber - FirstDay.DayNumber)));
        file.Write(bytes);
    }

    private static void Centimetres16(MemoryStream file, double metres)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(bytes, metres < 0 ? (short)-1 : (short)Math.Round(metres * 100));
        file.Write(bytes);
    }
}
