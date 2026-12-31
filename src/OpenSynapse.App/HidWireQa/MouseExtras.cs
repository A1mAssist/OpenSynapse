#if DEBUG
using OpenSynapse.Windows.Protocols;
using Board = OpenSynapse.Windows.Protocols.RazerOnboardProfileProtocol;
using Curve = OpenSynapse.Windows.Protocols.RazerDynamicSensitivityProtocol;
using Scroll = OpenSynapse.Windows.Protocols.RazerProfiledScrollProtocol;
using Setting = OpenSynapse.Windows.Protocols.RazerProfiledScrollSetting;
using Wheel = OpenSynapse.Windows.Protocols.RazerScrollWheelProtocol;
using Haptic = OpenSynapse.Windows.Protocols.RazerHapticoreScrollProtocol;

namespace OpenSynapse.App;

internal static partial class HidWireQa
{
    private static void VerifyMouseExtrasWireData()
    {
        const byte tx = 0xAC;
        // Independent of the production frame encoder and command tables.
        static byte[] Frame(string tuple, byte status = 2)
        {
            var frame = new byte[91];
            frame[1] = status;
            frame[2] = tx;
            Convert.FromHexString(tuple).CopyTo(frame, 6);
            foreach (var value in frame.AsSpan(3, 86)) frame[89] ^= value;
            return frame;
        }
        static void Check(bool valid, string name)
        {
            if (!valid) throw new InvalidOperationException($"Mouse extras QA failed: {name}.");
        }
        static byte[] Request(byte[] actual, string tuple)
        {
            Check(actual.SequenceEqual(Frame(tuple, 0)), tuple);
            return actual;
        }
        static void Reject<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Mouse extras QA accepted {name}.");
        }

        Request(Board.CreateAltGetMaxProfilesSupportedRequest(tx), "010389");
        Request(Board.CreateAltGetNumberOfProfilesRequest(tx), "010380");
        Request(Board.CreateAltCreateNewProfileRequest(tx, 3), "01030203");
        Request(Board.CreateAltDeleteProfileRequest(tx, 3), "01030303");
        Request(Board.CreateAltSetActiveProfileIdRequest(tx, 3), "01030403");
        var alt = Request(Board.CreateAltGetActiveProfileIdRequest(tx), "010383");
        var max = Request(Board.CreateGetMaxProfilesSupportedRequest(tx), "01058A");
        var count = Request(Board.CreateGetNumberOfProfilesRequest(tx), "010580");
        var ids = Request(Board.CreateGetProfileIdsRequest(tx), "500581");
        Request(Board.CreateNewProfileRequest(tx, 3), "01050203");
        Request(Board.CreateDeleteProfileRequest(tx, 3), "01050303");
        Request(Board.CreateSetProfileResetRequest(tx, 3), "01050B03");
        Request(Board.CreateSetActiveProfileIdRequest(tx, 3), "01050403");
        Request(Board.CreateGetActiveProfileIdRequest(tx), "010584");
        Request(Board.CreateSetProfileColorRequest(tx, 3, 17, 34, 51), "04050C03112233");
        var color = Request(Board.CreateGetProfileColorRequest(tx, 3), "04058C03");
        var name = Request(Board.CreateGetProfileNameRequest(tx, 3, 192, 58), "3F05880300C00000");
        var tail = Enumerable.Range(1, 58).Select(i => (byte)i).ToArray();
        Request(Board.CreateSetProfileNameRequest(tx, 3, 192, 250, tail), "3F05080300C000FA" + Convert.ToHexString(tail));
        Check(Board.ParseMaxProfilesSupported(Frame("01058A05"), max) == 5 && Board.ParseNumberOfProfiles(Frame("01058002"), count) == 2 &&
            Board.ParseProfileId(Frame("01038303"), alt) == 3, "profile counters");
        var shortList = Frame("04058102010399");
        shortList[89] ^= 0x99; // Some firmware checksums only the populated prefix; transport already verified it.
        Check(Board.ParseProfileIds(shortList, ids).SequenceEqual(new byte[] { 1, 3 }), "short profile list");
        Reject<InvalidOperationException>(() => Board.ParseProfileIds(Frame("000581"), ids), "missing profile count");
        Check(Board.ParseProfileColor(Frame("04058C03112233"), color) == new RazerProfileColor(3, 17, 34, 51), "RGB");
        Check(Board.ParseProfileNameChunk(Frame("3F05880300C000FA" + Convert.ToHexString(tail)), name, 3, 192).SequenceEqual(tail), "profile tail");
        Reject<InvalidOperationException>(() => Board.ParseProfileNameChunk(Frame("3F05880300BF"), name, 3, 192), "wrong name offset");
        var guid = new Guid("00112233-4455-6677-8899-aabbccddeeff");
        var pointer = Board.CreateProfilePointerStructure(guid);
        Convert.FromHexString("E99BB70041").CopyTo(pointer, 16);
        Check(pointer.Length == 250 && Board.ProfileNameChunkSize == 64 && Convert.ToHexString(pointer, 0, 16) == "33221100554477668899AABBCCDDEEFF" &&
            Board.DecodeProfileGuid(pointer) == guid && Board.DecodeProfileName(pointer) == "\u96f7", "profile GUID and UTF-8");

        var state = Request(Curve.CreateGetStateRequest(tx), "020B9001");
        Request(Curve.CreateSetStateRequest(tx, true), "020B100101");
        var mode = Request(Curve.CreateGetModeRequest(tx), "020B9101");
        Request(Curve.CreateSetModeRequest(tx, 3), "020B110103");
        var curve = Request(Curve.CreateGetCurveDataRequest(tx, 248, 2), "250B930103FAF802");
        Request(Curve.CreateSetCurveDataRequest(tx, 248, [1, -2]), "250B130103FAF8020000803F000000C0");
        Check(Curve.ParseEnabled(Frame("020B900101"), state) && Curve.ParseMode(Frame("020B910103"), mode) == 3 &&
            Curve.PointsPerPacket == 8 && Curve.PacketDelayMs == 15, "acceleration state and chunking");
        Check(Curve.ParseCurveData(Frame("250B930103FAF8020000803F000000C0"), curve).SequenceEqual(new float[] { 1, -2 }), "acceleration last chunk");
        Reject<InvalidDataException>(() => Curve.ParseCurveData(Frame("250B930103FAF702"), curve), "wrong curve offset");
        Reject<InvalidDataException>(() => Curve.ParseCurveData(Frame("250B930103FAF8020000807F"), curve), "infinite point");
        Reject<ArgumentOutOfRangeException>(() => Curve.CreateGetCurveDataRequest(tx, 249, 2), "curve overflow");
        Reject<ArgumentException>(() => Curve.CreateSetCurveDataRequest(tx, 0, [float.NaN]), "NaN point");

        foreach (var (setting, get, set, value) in new (Setting, string, string, byte)[]
        {
            (Setting.Mode, "0202B0", "020230", 2),
            (Setting.EnabledModes, "02158B", "02150B", 7),
            (Setting.Acceleration, "020296", "020216", 1),
            (Setting.AccelerationLevel, "0202A2", "020222", 3),
            (Setting.SmartReel, "500297", "500217", 1),
            (Setting.SmartReelLevel, "0202A3", "020223", 3),
            (Setting.FreeNotchedMode, "020294", "020214", 1),
        })
        {
            var read = Request(Scroll.Get(tx, 3, setting), get + "03");
            Request(Scroll.Set(tx, 3, setting, value), set + $"03{value:X2}");
            Check(Scroll.Parse(Frame(get + $"03{value:X2}"), read, setting) == value, setting.ToString());
            Reject<InvalidDataException>(() => Scroll.Parse(Frame(get + $"02{value:X2}"), read, setting), "wrong scroll profile");
            Reject<InvalidDataException>(() => Scroll.Set(tx, 3, setting, 255), "invalid profiled scroll value");
        }
        Reject<ArgumentOutOfRangeException>(() => Scroll.Get(tx, 0, Setting.Mode), "profile zero");
        var threshold = Scroll.Get(tx, 1, Setting.SmartReelLevel);
        Check(Scroll.Parse(Frame("0202A30100"), threshold, Setting.SmartReelLevel) == 0, "unreported Smart Reel threshold");
        Reject<InvalidDataException>(() => Scroll.Parse(Frame("0202A30200"), threshold, Setting.SmartReelLevel), "wrong threshold slot");
        Reject<InvalidDataException>(() => Scroll.Parse(Frame("0202A30104"), threshold, Setting.SmartReelLevel), "invalid threshold");
        Reject<InvalidDataException>(() => Scroll.Set(tx, 1, Setting.SmartReelLevel, 0), "writing an unreported threshold");
        Reject<InvalidDataException>(() => Scroll.Parse(Frame("0202230100"), Scroll.Set(tx, 1, Setting.SmartReelLevel, 2),
            Setting.SmartReelLevel), "zero threshold acknowledgement");
        Reject<InvalidDataException>(() => Scroll.Parse(Frame("0202A20100"), Scroll.Get(tx, 1, Setting.AccelerationLevel),
            Setting.AccelerationLevel), "zero acceleration level");
        var free = Request(Wheel.CreateGetScrollFreeNotchedModeRequest(tx), "020294");
        Request(Wheel.CreateSetScrollFreeNotchedModeRequest(tx, RazerScrollFreeNotchedMode.FreeSpinMode), "0202140001");
        var raw = Request(Wheel.CreateGetScrollVirtualAccelerationLevelRequest(tx), "0202A2");
        Request(Wheel.CreateSetScrollVirtualAccelerationLevelRequest(tx, 255), "02022200FF");
        var tactile = Request(Wheel.CreateGetScrollTactileModeRequest(tx, 2), "0202B002");
        Request(Wheel.CreateSetScrollTactileModeRequest(tx, RazerScrollTactileMode.MicroTactile, 2), "0202300202");
        Check(Wheel.ParseScrollFreeNotchedMode(Frame("0202940001"), free).Mode == RazerScrollFreeNotchedMode.FreeSpinMode &&
            Wheel.ParseScrollVirtualAccelerationLevel(Frame("0202A200FF"), raw).Level == 255 &&
            Wheel.ParseScrollTactileMode(Frame("0202B00202"), tactile).Mode == RazerScrollTactileMode.MicroTactile, "unprofiled scroll path");

        const string tickData = "030601030000803F0000004000004040000080400000A040";
        const string generatorData = "030601070000803F000000400000404000008040012302340345";
        const string tableData = "030602012300010000803F000000C0";
        const string metadata = "0328020100030405060102030405060708090AFFFF1112131415161718191AFFFF";
        var active = Request(Haptic.CreateGetActiveStageRequest(tx, 3), "02158003");
        Request(Haptic.CreateSetActiveStageRequest(tx, 3, 6), "0215000306");
        var stages = Request(Haptic.CreateGetMaxStageRequest(tx, 3), "02158103");
        Request(Haptic.CreateSetMaxStageRequest(tx, 3, 6), "0215010306");
        var tick = Request(Haptic.CreateGetTickSettingRequest(tx, 3, 6), "5015820306");
        Request(Haptic.CreateSetTickSettingRequest(tx, 3, 6, true, RazerHapticoreScrollTickMode.Mode4, 1, 2, 3, 4, 5), "501502" + tickData);
        var generator = Request(Haptic.CreateGetGeneratorSettingRequest(tx, 3, 6), "5015830306");
        Request(Haptic.CreateSetGeneratorSettingRequest(tx, 3, 6, true, 7, 1, 2, 3, 4, 0x123, 0x234, 0x345), "501503" + generatorData);
        const RazerHapticoreScrollTableClass ccw = RazerHapticoreScrollTableClass.CcwTable;
        var table = Request(Haptic.CreateGetGeneratorTableRequest(tx, 3, 6, ccw, 0x123, 1), "50158403060201230001");
        Request(Haptic.CreateSetGeneratorTableRequest(tx, 3, 6, ccw, 0x123, [new(1, -2)]), "501504" + tableData);
        var limits = Request(Haptic.CreateGetGeneratorTableMaxPointCountRequest(tx), "061585");
        var version = Request(Haptic.CreateGetLibraryVersionRequest(tx), "021586");
        var info = Request(Haptic.CreateGetStageInformationRequest(tx, 3), "09158703");
        var types = Enum.GetValues<RazerHapticoreScrollStageType>();
        Request(Haptic.CreateSetStageInformationRequest(tx, 3, 2, 6, types), "091507030206818283848586");
        var browser = Request(Haptic.CreateGetBrowserModeRequest(tx), "011588");
        Request(Haptic.CreateSetBrowserModeRequest(tx, true), "01150801");
        var meta = Request(Haptic.CreateGetGeneratorCustomMetaDataRequest(tx, 3), "50158903");
        var up = new RazerHapticoreScrollDirection([new(1, 2), new(3, 4), new(5, 6), new(7, 8), new(9, 10)]);
        var down = new RazerHapticoreScrollDirection([new(17, 18), new(19, 20), new(21, 22), new(23, 24), new(25, 26)]);
        Request(Haptic.CreateSetGeneratorCustomMetaDataRequest(tx, 3, 2, true, false, 3, 4, 5, 6, up, down), "501509" + metadata);
        var reset = Request(Haptic.CreateSetStageResetRequest(tx, 3, 6), "02150A0306");
        Check(Haptic.ParseActiveStage(Frame("0215800302"), active) == new RazerHapticoreScrollProfileStageState(3, 2) &&
            Haptic.ParseMaxStage(Frame("0215810306"), stages) == new RazerHapticoreScrollProfileMaxStageState(3, 6) &&
            Haptic.ParseStageReset(Frame("02150A0000"), reset) == new RazerHapticoreScrollProfileStageState(3, 6), "stage and reset echo");
        Check(Haptic.ParseTickSetting(Frame("501582" + tickData), tick) == new RazerHapticoreScrollTickSettingState(
            3, 6, true, RazerHapticoreScrollTickMode.Mode4, 1, 2, 3, 4, 5), "tick floats");
        Check(Haptic.ParseGeneratorSetting(Frame("501583" + generatorData), generator) == new RazerHapticoreScrollGeneratorSettingState(
            3, 6, true, 7, 1, 2, 3, 4, 0x123, 0x234, 0x345), "mixed-endian generator");
        var page = Haptic.ParseGeneratorTable(Frame("501584" + tableData), table);
        Check(page is { ProfileId: 3, Stage: 6, TableClass: ccw, PointOffset: 0x123, PointSize: 1, Points: [{ X: 1, Y: -2 }] } &&
            Haptic.MaxGeneratorTablePoints == 9 && Haptic.NativeGeneratorTableChunkPoints == 8 && Haptic.CustomStage == 6, "generator chunks");
        Check(Haptic.ParseGeneratorTableMaxPointCount(Frame("061585012302340345"), limits) ==
            new RazerHapticoreScrollTableMaxPointCountState(0x123, 0x234, 0x345), "table limits");
        Check(Haptic.ParseLibraryVersion(Frame("0215860102"), version) == new RazerHapticoreScrollLibraryVersionState(1, 2) &&
            Haptic.ParseBrowserMode(Frame("01158801"), browser).Enabled, "library and browser mode");
        var stageInfo = Haptic.ParseStageInformation(Frame("091587030206818283848586"), info);
        Check(stageInfo is { ProfileId: 3, ActiveStage: 2, MaxStage: 6 } && stageInfo.StageTypes.SequenceEqual(types), "stage types");
        var reply = Frame("501589" + metadata);
        var directions = Haptic.ParseGeneratorCustomMetaData(reply, meta);
        Check(directions is { ProfileId: 3, Size: 40, Order: 2, IsActive: true, IsLink: false, UpScrollSteps: 3,
            UpScrollTension: 4, DownScrollSteps: 5, DownScrollTension: 6 } && directions.UpDirection.ControlPoints.SequenceEqual(up.ControlPoints) &&
            directions.DownDirection.ControlPoints.SequenceEqual(down.ControlPoints), "direction metadata");
        var bytes = Haptic.ParseGeneratorCustomMetaDataRaw(reply, meta);
        bytes[0] = 1;
        Request(Haptic.CreateSetGeneratorCustomMetaDataRawRequest(tx, 3, bytes), "501509" + metadata);
        Check(bytes.Length == 40 && bytes[0] == 1, "raw metadata stays immutable");
        reply[89] ^= 1;
        Reject<InvalidOperationException>(() => Haptic.ParseGeneratorCustomMetaDataRaw(reply, meta), "metadata checksum");
        Reject<InvalidOperationException>(() => Haptic.ParseActiveStage(Frame("0215810306"), active), "wrong command");
        Reject<InvalidOperationException>(() => Haptic.ParseGeneratorTable(Frame("5015840306020123000A"), table), "oversize table");
        Reject<ArgumentOutOfRangeException>(() => Haptic.CreateSetGeneratorTableRequest(tx, 3, 6, ccw, 0,
            new RazerHapticoreScrollGeneratorPoint[10]), "oversize table write");
    }
}
#endif
