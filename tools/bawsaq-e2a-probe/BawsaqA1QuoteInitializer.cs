// ---------------------------------------------------------------------------
// BawsaqA1QuoteInitializer — Stage E2d-A1 RAM-only initial BAWSAQ quote loader
//
// Target : ScriptHookVDotNetEnhanced (SHVDNE) v1.1.0.6, API v3, net48, C# 5
// Scope  : Strictly Stage A1 (no A2 history series, no dynamic updates, no
//          market events, no graph bypass, no save/YSC/C1 writes).
//
// Behavior:
//   - Waits in InitState.Waiting until Story Mode is active, not loading,
//     stock_controller (0xC9833B07) is running, Global_65064 == 0,
//     Global_57379 length == 80, LCN count == 41, BAWSAQ count == 39,
//     all 39 BAWSAQ .f_35 indices (0..38) and addresses are unique, and every
//     inner .f_14 history array has length == 16.
//   - Snapshots pre-write RAM values of all 39 BAWSAQ records, all 41 LCN
//     records, and Global_65066 in memory before any write.
//   - Writes deterministic IEEE-754 exact prices P(f_35) = 18.50f + f_35 * 6.25f
//     ($18.50 .. $256.00) to .f_9, .f_31, .f_32, .f_14[0]; clears .f_33 = 0,
//     .f_34 = 0, .f_13 = 0, .f_14[1..15] = 0; verifies read-back per record
//     (aborts immediately on mismatch); sets Global_65066 = 1 once.
//   - Transitions to InitState.Success (no further writes on ticks).
//   - Hotkeys (non-overlapping with F7/F8/F9/F10):
//       F11       : Read-back all 39 BAWSAQ + 41 LCN records vs snapshot (read-only)
//       Shift+F11 : Idempotent manual re-run check (re-writes exact A1 constants)
//       F12       : RAM Rollback Option 1 (restores pre-write BAWSAQ snapshot)
// ---------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using GTA;
using GTA.Native;
using WinForms = System.Windows.Forms;

namespace BawsaqE2aThreadProbe
{
    public class BawsaqA1QuoteInitializer : Script
    {
        public const string ComponentVersion = "1.0.1";

        private const int HashStockController = unchecked((int)0xC9833B07);
        private const int GlobalCatalogBase = 57379;
        private const int ExpectedCatalogCount = 80;
        private const int ExpectedBawsaqCount = 39;
        private const int ExpectedLcnCount = 41;
        private const int RecordStride = 36;
        private const int HistoryLength = 16;

        private const int FieldName = 0;
        private const int FieldTicker = 4;
        private const int FieldExchange = 8;
        private const int FieldPrice = 9;
        private const int FieldHistHead = 13;
        private const int FieldHistLen = 14;
        private const int FieldHistItemsBase = 15;
        private const int FieldHigh = 31;
        private const int FieldLow = 32;
        private const int FieldChange = 33;
        private const int FieldPctChange = 34;
        private const int FieldLocalIndex = 35;

        private const int GlobalStockInitBusy = 65064;
        private const int GlobalTickerRefresh = 65066;
        private const int GlobalBawsaqError = 65065;
        private const int GlobalUnknown80362 = 80362;

        private const float BasePrice = 18.50f;
        private const float PriceStep = 6.25f;
        private const float MaxValidFloat = 1.0e30f;
        private const float FloatTolerance = 1.0e-5f;

        private const int TickIntervalMs = 500;
        private const int ManualDebounceMs = 800;
        private const int StabilityVerifyIntervalSeconds = 60;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public enum InitState
        {
            Waiting = 0,
            Executing = 1,
            Success = 2,
            Error = 3,
            RolledBack = 4
        }

        private struct RecordSnapshot
        {
            public int Index;
            public int LocalIndex;
            public int Exchange;
            public string NameKey;
            public string TickerKey;
            public float Price;
            public float High;
            public float Low;
            public float Change;
            public float PctChange;
            public int HistHead;
            public float[] Hist;
        }

        private InitState _state = InitState.Waiting;
        private string _logPath;
        private string _lastWaitReason;
        private DateTime _lastManualUtc = DateTime.MinValue;
        private DateTime _lastStabilityCheckUtc = DateTime.MinValue;
        private bool _hasPreWriteSnapshot;
        private int _preWriteG65066;
        private List<RecordSnapshot> _preWriteBawsaq;
        private List<RecordSnapshot> _preWriteLcn;

        public BawsaqA1QuoteInitializer()
        {
            Interval = TickIntervalMs;
            Tick += OnTick;
            KeyDown += OnKeyDown;
            Aborted += OnAborted;

            _logPath = ResolveLogPath();
            WriteHeader();
        }

        private string ResolveLogPath()
        {
            try
            {
                string dir = Path.GetDirectoryName(Filename);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    string path = Path.Combine(dir, "bawsaq-e2d-a1-runtime.log");
                    File.AppendAllText(path, string.Empty, Utf8NoBom);
                    return path;
                }
            }
            catch (Exception)
            {
            }
            return Path.Combine(Path.GetTempPath(), "bawsaq-e2d-a1-runtime.log");
        }

        private void WriteLine(string message)
        {
            if (string.IsNullOrEmpty(_logPath))
            {
                return;
            }
            string line = "[" +
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) +
                "] [state=" + _state.ToString() + "] " + message;
            try
            {
                File.AppendAllText(_logPath, line + Environment.NewLine, Utf8NoBom);
            }
            catch (Exception)
            {
            }
        }

        private static string Sanitize(string text)
        {
            if (text == null)
            {
                return string.Empty;
            }
            string s = text.Replace('\r', ' ').Replace('\n', ' ');
            if (s.Length > 120)
            {
                s = s.Substring(0, 120);
            }
            return s;
        }

        private void WriteHeader()
        {
            WriteLine("==================== bawsaq-e2d-a1-runtime v" + ComponentVersion + " ====================");
            WriteLine("mode=RAM-ONLY A1 Initial Quotes (39 BAWSAQ entries, 41 LCN untouched)");
            WriteLine("formula=P(f_35) = 18.50f + f_35 * 6.25f ($18.50..$256.00)");
            WriteLine("hotkeys: F11 = read-back & LCN check | Shift+F11 = idempotent re-run | F12 = RAM rollback");
            try
            {
                Assembly shvdnAsm = typeof(Script).Assembly;
                WriteLine("shvdn=" + shvdnAsm.FullName);
            }
            catch (Exception ex)
            {
                WriteLine("shvdn=ERR:" + Sanitize(ex.Message));
            }
            try
            {
                WriteLine("game_file_version=" + Game.FileVersion +
                    " is_enhanced=" + Game.isEnhanced.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                WriteLine("game_version=ERR:" + Sanitize(ex.Message));
            }
            WriteLine("log_path=" + _logPath);
            WriteLine("========================================================================");
        }

        private static int RecordBase(int index)
        {
            return GlobalCatalogBase + 1 + index * RecordStride;
        }

        private static int FlatField(int index, int fieldOffset)
        {
            if (index < 0 || index >= ExpectedCatalogCount)
            {
                throw new ArgumentOutOfRangeException("index");
            }
            if (fieldOffset < 0 || fieldOffset >= RecordStride)
            {
                throw new ArgumentOutOfRangeException("fieldOffset");
            }
            return RecordBase(index) + fieldOffset;
        }

        private static int FlatHistoryItem(int index, int histIndex)
        {
            if (index < 0 || index >= ExpectedCatalogCount)
            {
                throw new ArgumentOutOfRangeException("index");
            }
            if (histIndex < 0 || histIndex >= HistoryLength)
            {
                throw new ArgumentOutOfRangeException("histIndex");
            }
            return RecordBase(index) + FieldHistItemsBase + histIndex;
        }

        private static int ReadGlobalInt(int flatAddress)
        {
            return GlobalVariable.Get(flatAddress).Read<int>();
        }

        private static float ReadGlobalFloat(int flatAddress)
        {
            return GlobalVariable.Get(flatAddress).Read<float>();
        }

        private static string ReadGlobalString(int flatAddress)
        {
            return GlobalVariable.Get(flatAddress).Read<string>() ?? string.Empty;
        }

        private static void WriteGlobalInt(int flatAddress, int value)
        {
            IntPtr address = GlobalVariable.Get(flatAddress).MemoryAddress;
            if (address == IntPtr.Zero)
            {
                throw new InvalidOperationException("GlobalVariable.Get returned a null address for slot " +
                    flatAddress.ToString(CultureInfo.InvariantCulture));
            }

            // RAGE scrValue is an 8-byte slot; store the int32 payload directly.
            Marshal.WriteInt64(address, (long)value);
        }

        private static void WriteGlobalFloat(int flatAddress, float value)
        {
            IntPtr address = GlobalVariable.Get(flatAddress).MemoryAddress;
            if (address == IntPtr.Zero)
            {
                throw new InvalidOperationException("GlobalVariable.Get returned a null address for slot " +
                    flatAddress.ToString(CultureInfo.InvariantCulture));
            }

            // Preserve the exact IEEE-754 float32 payload in the low dword of scrValue.
            int bits = BitConverter.ToInt32(BitConverter.GetBytes(value), 0);
            Marshal.WriteInt64(address, (long)(uint)bits);
        }

        private static bool IsValidPositivePrice(float value)
        {
            return !float.IsNaN(value) &&
                   !float.IsInfinity(value) &&
                   value > 0.0f &&
                   value < MaxValidFloat;
        }

        private static bool IsValidNonNegativeFinite(float value)
        {
            return !float.IsNaN(value) &&
                   !float.IsInfinity(value) &&
                   value >= 0.0f &&
                   value < MaxValidFloat;
        }

        private static bool IsFiniteFloat(float value)
        {
            return !float.IsNaN(value) &&
                   !float.IsInfinity(value) &&
                   Math.Abs(value) < MaxValidFloat;
        }

        private static bool ApproxEqual(float a, float b)
        {
            return !float.IsNaN(a) && !float.IsNaN(b) && Math.Abs(a - b) <= FloatTolerance;
        }

        private static bool ExactOrApproxFloatEqual(float a, float b)
        {
            int bitsA = BitConverter.ToInt32(BitConverter.GetBytes(a), 0);
            int bitsB = BitConverter.ToInt32(BitConverter.GetBytes(b), 0);
            if (bitsA == bitsB)
            {
                return true;
            }
            if (float.IsNaN(a) && float.IsNaN(b))
            {
                return true;
            }
            return !float.IsNaN(a) && !float.IsNaN(b) &&
                   !float.IsInfinity(a) && !float.IsInfinity(b) &&
                   Math.Abs(a - b) <= FloatTolerance;
        }

        private static float ExpectedA1Price(int localIndex)
        {
            return BasePrice + localIndex * PriceStep;
        }

        private static string SafeLocalized(string labelKey)
        {
            if (string.IsNullOrEmpty(labelKey))
            {
                return string.Empty;
            }
            try
            {
                return Sanitize(Game.GetLocalizedString(labelKey));
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static RecordSnapshot CaptureRecord(int index)
        {
            RecordSnapshot snap = new RecordSnapshot();
            snap.Index = index;
            snap.NameKey = ReadGlobalString(FlatField(index, FieldName));
            snap.TickerKey = ReadGlobalString(FlatField(index, FieldTicker));
            snap.Exchange = ReadGlobalInt(FlatField(index, FieldExchange));
            snap.LocalIndex = ReadGlobalInt(FlatField(index, FieldLocalIndex));
            snap.Price = ReadGlobalFloat(FlatField(index, FieldPrice));
            snap.High = ReadGlobalFloat(FlatField(index, FieldHigh));
            snap.Low = ReadGlobalFloat(FlatField(index, FieldLow));
            snap.Change = ReadGlobalFloat(FlatField(index, FieldChange));
            snap.PctChange = ReadGlobalFloat(FlatField(index, FieldPctChange));
            snap.HistHead = ReadGlobalInt(FlatField(index, FieldHistHead));
            snap.Hist = new float[HistoryLength];
            for (int j = 0; j < HistoryLength; j++)
            {
                snap.Hist[j] = ReadGlobalFloat(FlatHistoryItem(index, j));
            }
            return snap;
        }

        private bool ValidatePreconditions(out List<int> targetBawsaqIndices, out List<int> lcnIndices, out string waitReason, out string fatalError)
        {
            targetBawsaqIndices = new List<int>();
            lcnIndices = new List<int>();
            waitReason = null;
            fatalError = null;

            try
            {
                if (Function.Call<bool>(Hash.NETWORK_IS_GAME_IN_PROGRESS))
                {
                    waitReason = "NETWORK_IS_GAME_IN_PROGRESS=true (Story Mode only)";
                    return false;
                }

                if (Game.IsLoading)
                {
                    waitReason = "Game.IsLoading=true";
                    return false;
                }

                int stockThreads = Function.Call<int>(
                    Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH,
                    HashStockController);
                if (stockThreads <= 0)
                {
                    waitReason = "stock_controller thread not active yet";
                    return false;
                }

                int g65064 = ReadGlobalInt(GlobalStockInitBusy);
                if (g65064 != 0)
                {
                    waitReason = "Global_65064=" + g65064.ToString(CultureInfo.InvariantCulture) + " (vanilla init busy)";
                    return false;
                }

                int outerLen = ReadGlobalInt(GlobalCatalogBase);
                if (outerLen == 0)
                {
                    waitReason = "Global_57379 length=0 (not allocated yet)";
                    return false;
                }
                if (outerLen != ExpectedCatalogCount)
                {
                    fatalError = "Unexpected Global_57379 length=" + outerLen.ToString(CultureInfo.InvariantCulture) + " (expected 80)";
                    return false;
                }

                Dictionary<int, int> seenBaseFlat = new Dictionary<int, int>();
                Dictionary<long, int> seenMemAddr = new Dictionary<long, int>();
                bool[] seenLocalBawsaq = new bool[ExpectedBawsaqCount];
                int lcnPositivePrices = 0;

                for (int i = 0; i < ExpectedCatalogCount; i++)
                {
                    int ex = ReadGlobalInt(FlatField(i, FieldExchange));
                    int histLen = ReadGlobalInt(FlatField(i, FieldHistLen));
                    if (histLen != HistoryLength)
                    {
                        if (ex == 0 && histLen == 0)
                        {
                            waitReason = "Global_57379[" + i.ToString(CultureInfo.InvariantCulture) + "].f_14 length=0 (func_107 pending)";
                            return false;
                        }
                        fatalError = "Unexpected .f_14 length=" + histLen.ToString(CultureInfo.InvariantCulture) + " at i=" + i.ToString(CultureInfo.InvariantCulture);
                        return false;
                    }

                    if (ex == 1)
                    {
                        int flatBase = RecordBase(i);
                        long memAddr = GlobalVariable.Get(flatBase).MemoryAddress.ToInt64();
                        if (seenBaseFlat.ContainsKey(flatBase) || seenMemAddr.ContainsKey(memAddr))
                        {
                            fatalError = "Duplicate target record address at i=" + i.ToString(CultureInfo.InvariantCulture);
                            return false;
                        }
                        seenBaseFlat[flatBase] = i;
                        seenMemAddr[memAddr] = i;

                        int localIdx = ReadGlobalInt(FlatField(i, FieldLocalIndex));
                        if (localIdx < 0 || localIdx >= ExpectedBawsaqCount)
                        {
                            fatalError = "BAWSAQ record i=" + i.ToString(CultureInfo.InvariantCulture) + " has invalid .f_35=" + localIdx.ToString(CultureInfo.InvariantCulture);
                            return false;
                        }
                        if (seenLocalBawsaq[localIdx])
                        {
                            fatalError = "Duplicate BAWSAQ .f_35=" + localIdx.ToString(CultureInfo.InvariantCulture) + " at i=" + i.ToString(CultureInfo.InvariantCulture);
                            return false;
                        }
                        seenLocalBawsaq[localIdx] = true;

                        string nKey = ReadGlobalString(FlatField(i, FieldName));
                        string tKey = ReadGlobalString(FlatField(i, FieldTicker));
                        if (string.IsNullOrEmpty(nKey) || string.IsNullOrEmpty(tKey))
                        {
                            waitReason = "Empty BAWSAQ label key at i=" + i.ToString(CultureInfo.InvariantCulture) + " (func_107 pending)";
                            return false;
                        }

                        targetBawsaqIndices.Add(i);
                    }
                    else if (ex == 0)
                    {
                        lcnIndices.Add(i);
                        if (ReadGlobalFloat(FlatField(i, FieldPrice)) > 0.0f)
                        {
                            lcnPositivePrices++;
                        }
                    }
                    else
                    {
                        fatalError = "Unexpected .f_8=" + ex.ToString(CultureInfo.InvariantCulture) + " at i=" + i.ToString(CultureInfo.InvariantCulture);
                        return false;
                    }
                }

                if (targetBawsaqIndices.Count == 0)
                {
                    waitReason = "BAWSAQ count=0 (func_107 has not populated .f_8 == 1 yet)";
                    return false;
                }
                if (targetBawsaqIndices.Count != ExpectedBawsaqCount)
                {
                    fatalError = "Unexpected BAWSAQ count=" + targetBawsaqIndices.Count.ToString(CultureInfo.InvariantCulture) + " (expected 39)";
                    return false;
                }
                if (lcnIndices.Count != ExpectedLcnCount)
                {
                    fatalError = "Unexpected LCN count=" + lcnIndices.Count.ToString(CultureInfo.InvariantCulture) + " (expected 41)";
                    return false;
                }
                if (lcnPositivePrices < ExpectedLcnCount)
                {
                    waitReason = "LCN positive prices=" + lcnPositivePrices.ToString(CultureInfo.InvariantCulture) + "/41 (func_94/func_91 pending)";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                fatalError = "Precondition exception: " + Sanitize(ex.Message);
                return false;
            }
        }

        private static List<RecordSnapshot> CaptureLcnList(List<int> lcnIndices)
        {
            List<RecordSnapshot> list = new List<RecordSnapshot>(lcnIndices.Count);
            for (int k = 0; k < lcnIndices.Count; k++)
            {
                list.Add(CaptureRecord(lcnIndices[k]));
            }
            return list;
        }

        private void CapturePreWriteSnapshots(List<int> bawsaqIndices, List<int> lcnIndices)
        {
            _preWriteG65066 = ReadGlobalInt(GlobalTickerRefresh);
            _preWriteBawsaq = new List<RecordSnapshot>(bawsaqIndices.Count);
            for (int k = 0; k < bawsaqIndices.Count; k++)
            {
                _preWriteBawsaq.Add(CaptureRecord(bawsaqIndices[k]));
            }

            _preWriteLcn = CaptureLcnList(lcnIndices);
            _hasPreWriteSnapshot = true;
            WriteLine("PRE_SNAPSHOT captured: bawsaq=" + _preWriteBawsaq.Count.ToString(CultureInfo.InvariantCulture) +
                " lcn=" + _preWriteLcn.Count.ToString(CultureInfo.InvariantCulture) +
                " G65066=" + _preWriteG65066.ToString(CultureInfo.InvariantCulture) +
                " G65065=" + ReadGlobalInt(GlobalBawsaqError).ToString(CultureInfo.InvariantCulture) +
                " G80362=" + ReadGlobalInt(GlobalUnknown80362).ToString(CultureInfo.InvariantCulture));
        }

        private static bool VerifyBawsaqIdentityMatchesSnapshot(RecordSnapshot orig, out string error)
        {
            error = null;
            int ex = ReadGlobalInt(FlatField(orig.Index, FieldExchange));
            int localIdx = ReadGlobalInt(FlatField(orig.Index, FieldLocalIndex));
            string nKey = ReadGlobalString(FlatField(orig.Index, FieldName));
            string tKey = ReadGlobalString(FlatField(orig.Index, FieldTicker));
            if (ex != 1 || localIdx != orig.LocalIndex ||
                !string.Equals(nKey, orig.NameKey, StringComparison.Ordinal) ||
                !string.Equals(tKey, orig.TickerKey, StringComparison.Ordinal))
            {
                error = string.Format(CultureInfo.InvariantCulture,
                    "Identity mismatch at i={0}: expected(f8=1,f35={1},f0={2},f4={3}) got(f8={4},f35={5},f0={6},f4={7})",
                    orig.Index, orig.LocalIndex, orig.NameKey, orig.TickerKey, ex, localIdx, nKey, tKey);
                return false;
            }
            return true;
        }

        private bool VerifySingleBawsaqRecord(int i, RecordSnapshot baseline, float expectedPrice, out string error)
        {
            if (!VerifyBawsaqIdentityMatchesSnapshot(baseline, out error))
            {
                return false;
            }

            float p = ReadGlobalFloat(FlatField(i, FieldPrice));
            float hi = ReadGlobalFloat(FlatField(i, FieldHigh));
            float lo = ReadGlobalFloat(FlatField(i, FieldLow));
            float ch = ReadGlobalFloat(FlatField(i, FieldChange));
            float pct = ReadGlobalFloat(FlatField(i, FieldPctChange));
            int head = ReadGlobalInt(FlatField(i, FieldHistHead));
            float h0 = ReadGlobalFloat(FlatHistoryItem(i, 0));

            if (!IsValidPositivePrice(p) || !IsValidPositivePrice(hi) || !IsValidPositivePrice(lo) || !IsValidPositivePrice(h0) ||
                !IsFiniteFloat(ch) || !IsFiniteFloat(pct))
            {
                error = "Invalid float (NaN/Inf/<=0/FLT_MAX) at i=" + i.ToString(CultureInfo.InvariantCulture);
                return false;
            }

            if (!ApproxEqual(p, expectedPrice) || !ApproxEqual(hi, expectedPrice) ||
                !ApproxEqual(lo, expectedPrice) || !ApproxEqual(h0, expectedPrice) ||
                !ApproxEqual(ch, 0.0f) || !ApproxEqual(pct, 0.0f) || head != 0)
            {
                error = string.Format(CultureInfo.InvariantCulture,
                    "Read-back mismatch at i={0}: expected={1:0.00} got(f9={2:0.###},f31={3:0.###},f32={4:0.###},f33={5:0.###},f34={6:0.###},f13={7},f14[0]={8:0.###})",
                    i, expectedPrice, p, hi, lo, ch, pct, head, h0);
                return false;
            }

            for (int j = 1; j < HistoryLength; j++)
            {
                float hj = ReadGlobalFloat(FlatHistoryItem(i, j));
                if (!IsValidNonNegativeFinite(hj) || !ApproxEqual(hj, 0.0f))
                {
                    error = "History slot .f_14[" + j.ToString(CultureInfo.InvariantCulture) + "] != 0 at i=" + i.ToString(CultureInfo.InvariantCulture);
                    return false;
                }
            }
            return true;
        }

        private static bool VerifyRestoredBawsaqRecord(RecordSnapshot orig, out string error)
        {
            if (!VerifyBawsaqIdentityMatchesSnapshot(orig, out error))
            {
                return false;
            }

            int i = orig.Index;
            float p = ReadGlobalFloat(FlatField(i, FieldPrice));
            float hi = ReadGlobalFloat(FlatField(i, FieldHigh));
            float lo = ReadGlobalFloat(FlatField(i, FieldLow));
            float ch = ReadGlobalFloat(FlatField(i, FieldChange));
            float pct = ReadGlobalFloat(FlatField(i, FieldPctChange));
            int head = ReadGlobalInt(FlatField(i, FieldHistHead));

            if (!ExactOrApproxFloatEqual(p, orig.Price) ||
                !ExactOrApproxFloatEqual(hi, orig.High) ||
                !ExactOrApproxFloatEqual(lo, orig.Low) ||
                !ExactOrApproxFloatEqual(ch, orig.Change) ||
                !ExactOrApproxFloatEqual(pct, orig.PctChange) ||
                head != orig.HistHead)
            {
                error = string.Format(CultureInfo.InvariantCulture,
                    "Restored scalar mismatch at i={0}: expected(f9={1},f31={2},f32={3},f33={4},f34={5},f13={6}) got(f9={7},f31={8},f32={9},f33={10},f34={11},f13={12})",
                    i, orig.Price, orig.High, orig.Low, orig.Change, orig.PctChange, orig.HistHead,
                    p, hi, lo, ch, pct, head);
                return false;
            }

            for (int j = 0; j < HistoryLength; j++)
            {
                float hj = ReadGlobalFloat(FlatHistoryItem(i, j));
                if (!ExactOrApproxFloatEqual(hj, orig.Hist[j]))
                {
                    error = string.Format(CultureInfo.InvariantCulture,
                        "Restored .f_14[{0}] mismatch at i={1}: expected={2} got={3}",
                        j, i, orig.Hist[j], hj);
                    return false;
                }
            }
            return true;
        }

        private static bool VerifyLcnAgainstSnapshot(List<RecordSnapshot> baselineLcn, bool strictQuoteEquality, out int identityErrors, out int quoteDeltas, out string summaryError)
        {
            identityErrors = 0;
            quoteDeltas = 0;
            summaryError = null;
            if (baselineLcn == null)
            {
                summaryError = "Missing LCN snapshot";
                return false;
            }

            for (int k = 0; k < baselineLcn.Count; k++)
            {
                RecordSnapshot orig = baselineLcn[k];
                int i = orig.Index;
                int ex = ReadGlobalInt(FlatField(i, FieldExchange));
                int localIdx = ReadGlobalInt(FlatField(i, FieldLocalIndex));
                string nKey = ReadGlobalString(FlatField(i, FieldName));
                string tKey = ReadGlobalString(FlatField(i, FieldTicker));
                if (ex != 0 || localIdx != orig.LocalIndex ||
                    !string.Equals(nKey, orig.NameKey, StringComparison.Ordinal) ||
                    !string.Equals(tKey, orig.TickerKey, StringComparison.Ordinal))
                {
                    identityErrors++;
                    if (summaryError == null)
                    {
                        summaryError = "LCN identity changed at i=" + i.ToString(CultureInfo.InvariantCulture);
                    }
                    continue;
                }

                float p = ReadGlobalFloat(FlatField(i, FieldPrice));
                float hi = ReadGlobalFloat(FlatField(i, FieldHigh));
                float lo = ReadGlobalFloat(FlatField(i, FieldLow));
                float ch = ReadGlobalFloat(FlatField(i, FieldChange));
                float pct = ReadGlobalFloat(FlatField(i, FieldPctChange));
                int head = ReadGlobalInt(FlatField(i, FieldHistHead));

                if (!IsValidPositivePrice(p) || !IsFiniteFloat(ch) || !IsFiniteFloat(pct))
                {
                    identityErrors++;
                    if (summaryError == null)
                    {
                        summaryError = "LCN invalid float at i=" + i.ToString(CultureInfo.InvariantCulture);
                    }
                    continue;
                }

                bool quoteChanged = !ApproxEqual(p, orig.Price) || !ApproxEqual(hi, orig.High) ||
                    !ApproxEqual(lo, orig.Low) || !ApproxEqual(ch, orig.Change) ||
                    !ApproxEqual(pct, orig.PctChange) || head != orig.HistHead;
                if (!quoteChanged)
                {
                    for (int j = 0; j < HistoryLength; j++)
                    {
                        if (!ApproxEqual(ReadGlobalFloat(FlatHistoryItem(i, j)), orig.Hist[j]))
                        {
                            quoteChanged = true;
                            break;
                        }
                    }
                }
                if (quoteChanged)
                {
                    quoteDeltas++;
                    if (strictQuoteEquality && summaryError == null)
                    {
                        summaryError = "LCN quote changed unexpectedly during immediate write at i=" + i.ToString(CultureInfo.InvariantCulture);
                    }
                }
            }

            if (identityErrors > 0)
            {
                return false;
            }
            if (strictQuoteEquality && quoteDeltas > 0)
            {
                return false;
            }
            return true;
        }

        private void HandlePostWriteFailure(string trigger, string reason, int writtenCount)
        {
            WriteLine("POST_WRITE_FAILURE(" + trigger + ") after " +
                writtenCount.ToString(CultureInfo.InvariantCulture) + " record(s): " + reason +
                " -> starting automatic rollback from pre-write snapshot");
            bool rbOk = RollbackToPreWriteSnapshot("AUTO_ROLLBACK(" + trigger + ")");
            _state = InitState.Error;
            if (rbOk)
            {
                WriteLine("AUTO_ROLLBACK_OK(" + trigger + "): pre-write RAM state verified restored for all 39 BAWSAQ records; auto-init halted in Error state");
            }
            else
            {
                WriteLine("CRITICAL_WARNING(" + trigger + "): PARTIAL_INITIALIZATION_STATE — automatic rollback failed or could not verify all 39 records! DO NOT SAVE GAME and restart GTA5_Enhanced.exe!");
            }
        }

        private void ExecuteInitialization(string trigger)
        {
            List<int> bawsaqIndices;
            List<int> lcnIndices;
            string waitReason;
            string fatalError;

            if (!ValidatePreconditions(out bawsaqIndices, out lcnIndices, out waitReason, out fatalError))
            {
                if (fatalError != null)
                {
                    _state = InitState.Error;
                    WriteLine("ABORT(" + trigger + "): " + fatalError);
                }
                else if (!string.Equals(_lastWaitReason, waitReason, StringComparison.Ordinal))
                {
                    _lastWaitReason = waitReason;
                    WriteLine("WAIT: " + waitReason);
                }
                return;
            }

            _state = InitState.Executing;
            WriteLine("BEGIN(" + trigger + "): preconditions passed (G65064=0, 39 BAWSAQ, 41 LCN)");

            List<RecordSnapshot> runStartLcn;
            try
            {
                if (!_hasPreWriteSnapshot)
                {
                    CapturePreWriteSnapshots(bawsaqIndices, lcnIndices);
                }
                runStartLcn = CaptureLcnList(lcnIndices);
            }
            catch (Exception ex)
            {
                _state = InitState.Error;
                WriteLine("ABORT_SNAPSHOT(" + trigger + "): " + Sanitize(ex.Message));
                return;
            }

            bool anyWriteStarted = false;
            int writtenCount = 0;

            try
            {
                for (int k = 0; k < bawsaqIndices.Count; k++)
                {
                    int i = bawsaqIndices[k];
                    if (_preWriteBawsaq == null || k >= _preWriteBawsaq.Count || _preWriteBawsaq[k].Index != i)
                    {
                        string snapMismatch = "Snapshot index mismatch at k=" + k.ToString(CultureInfo.InvariantCulture) +
                            " i=" + i.ToString(CultureInfo.InvariantCulture);
                        if (anyWriteStarted)
                        {
                            HandlePostWriteFailure(trigger, snapMismatch, writtenCount);
                        }
                        else
                        {
                            _state = InitState.Error;
                            WriteLine("ABORT_WRITE(" + trigger + "): " + snapMismatch);
                        }
                        return;
                    }

                    RecordSnapshot snap = _preWriteBawsaq[k];

                    // Guard .f_8 == 1, .f_35, .f_0, .f_4 before writing each record
                    string idErr;
                    if (!VerifyBawsaqIdentityMatchesSnapshot(snap, out idErr))
                    {
                        if (anyWriteStarted)
                        {
                            HandlePostWriteFailure(trigger, "ABORT_WRITE identity error: " + idErr, writtenCount);
                        }
                        else
                        {
                            _state = InitState.Error;
                            WriteLine("ABORT_WRITE(" + trigger + "): " + idErr);
                        }
                        return;
                    }

                    float price = ExpectedA1Price(snap.LocalIndex);
                    if (!IsValidPositivePrice(price))
                    {
                        string priceErr = "Invalid computed price at i=" + i.ToString(CultureInfo.InvariantCulture);
                        if (anyWriteStarted)
                        {
                            HandlePostWriteFailure(trigger, priceErr, writtenCount);
                        }
                        else
                        {
                            _state = InitState.Error;
                            WriteLine("ABORT_WRITE(" + trigger + "): " + priceErr);
                        }
                        return;
                    }

                    anyWriteStarted = true;
                    WriteGlobalFloat(FlatField(i, FieldPrice), price);
                    WriteGlobalFloat(FlatField(i, FieldHigh), price);
                    WriteGlobalFloat(FlatField(i, FieldLow), price);
                    WriteGlobalFloat(FlatField(i, FieldChange), 0.0f);
                    WriteGlobalFloat(FlatField(i, FieldPctChange), 0.0f);
                    WriteGlobalInt(FlatField(i, FieldHistHead), 0);
                    WriteGlobalFloat(FlatHistoryItem(i, 0), price);
                    for (int j = 1; j < HistoryLength; j++)
                    {
                        WriteGlobalFloat(FlatHistoryItem(i, j), 0.0f);
                    }
                    writtenCount++;

                    // Immediate per-record read-back check: stop & auto-rollback immediately on failure
                    string rbErr;
                    if (!VerifySingleBawsaqRecord(i, snap, price, out rbErr))
                    {
                        HandlePostWriteFailure(trigger, "ABORT_READBACK: " + rbErr, writtenCount);
                        return;
                    }
                }

                // Set Global_65066 = 1 once to refresh ticker tape
                WriteGlobalInt(GlobalTickerRefresh, 1);

                // Full post-write verification sweep (39 BAWSAQ + 41 LCN)
                for (int k = 0; k < bawsaqIndices.Count; k++)
                {
                    int i = bawsaqIndices[k];
                    RecordSnapshot snap = _preWriteBawsaq[k];
                    float expected = ExpectedA1Price(snap.LocalIndex);
                    string err;
                    if (!VerifySingleBawsaqRecord(i, snap, expected, out err))
                    {
                        HandlePostWriteFailure(trigger, "ABORT_POST_VERIFY: " + err, writtenCount);
                        return;
                    }
                }

                int lcnIdErr;
                int lcnDeltas;
                string lcnErr;
                if (!VerifyLcnAgainstSnapshot(runStartLcn, true, out lcnIdErr, out lcnDeltas, out lcnErr))
                {
                    HandlePostWriteFailure(trigger,
                        "ABORT_LCN_VERIFY: idErr=" + lcnIdErr.ToString(CultureInfo.InvariantCulture) +
                        " quoteDeltas=" + lcnDeltas.ToString(CultureInfo.InvariantCulture) +
                        " err=" + (lcnErr ?? "none"),
                        writtenCount);
                    return;
                }
            }
            catch (Exception ex)
            {
                if (anyWriteStarted)
                {
                    HandlePostWriteFailure(trigger, "Exception during write/verify: " + Sanitize(ex.Message), writtenCount);
                }
                else
                {
                    _state = InitState.Error;
                    WriteLine("ABORT_EXCEPTION(" + trigger + "): " + Sanitize(ex.Message));
                }
                return;
            }

            _state = InitState.Success;
            _lastStabilityCheckUtc = DateTime.UtcNow;
            WriteLine("SUCCESS(" + trigger + "): wrote & verified 39/39 BAWSAQ records, 41/41 LCN untouched, G65066=1");
            DumpAllBawsaqReadBack("POST_INIT");
        }

        private void DumpAllBawsaqReadBack(string tag)
        {
            if (!_hasPreWriteSnapshot || _preWriteBawsaq == null)
            {
                WriteLine("READBACK(" + tag + "): no snapshot available");
                return;
            }

            int okCount = 0;
            for (int k = 0; k < _preWriteBawsaq.Count; k++)
            {
                RecordSnapshot snap = _preWriteBawsaq[k];
                int i = snap.Index;
                float expected = ExpectedA1Price(snap.LocalIndex);
                string err;
                bool ok = VerifySingleBawsaqRecord(i, snap, expected, out err);
                if (ok)
                {
                    okCount++;
                }
                string locName = SafeLocalized(snap.NameKey);
                string locTicker = SafeLocalized(snap.TickerKey);
                float p = ReadGlobalFloat(FlatField(i, FieldPrice));
                float hi = ReadGlobalFloat(FlatField(i, FieldHigh));
                float lo = ReadGlobalFloat(FlatField(i, FieldLow));
                float h0 = ReadGlobalFloat(FlatHistoryItem(i, 0));
                WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  [{0:00}] i={1:00} f35={2:00} flat_f9={3} key=({4}/{5}) gxt=({6}/{7}) f9={8:0.00} f31={9:0.00} f32={10:0.00} f14[0]={11:0.00} status={12}",
                    k + 1, i, snap.LocalIndex, FlatField(i, FieldPrice),
                    snap.NameKey, snap.TickerKey, locTicker, locName,
                    p, hi, lo, h0, ok ? "OK" : ("FAIL:" + err)));
            }

            int lcnIdErr;
            int lcnDeltas;
            string lcnErr;
            bool lcnOk = VerifyLcnAgainstSnapshot(_preWriteLcn, false, out lcnIdErr, out lcnDeltas, out lcnErr);
            WriteLine("READBACK_SUMMARY(" + tag + "): bawsaq_ok=" + okCount.ToString(CultureInfo.InvariantCulture) +
                "/39 lcn_identity_ok=" + lcnOk.ToString(CultureInfo.InvariantCulture) +
                " lcn_quote_deltas=" + lcnDeltas.ToString(CultureInfo.InvariantCulture) +
                " G65064=" + ReadGlobalInt(GlobalStockInitBusy).ToString(CultureInfo.InvariantCulture) +
                " G65065=" + ReadGlobalInt(GlobalBawsaqError).ToString(CultureInfo.InvariantCulture) +
                " G65066=" + ReadGlobalInt(GlobalTickerRefresh).ToString(CultureInfo.InvariantCulture));
        }

        private bool RollbackToPreWriteSnapshot(string source)
        {
            if (!_hasPreWriteSnapshot || _preWriteBawsaq == null)
            {
                WriteLine("ROLLBACK_ERROR(" + source + "): no pre-write snapshot captured");
                return false;
            }

            int restored = 0;
            int identityErrors = 0;
            int readbackOk = 0;
            int readbackErrors = 0;
            bool g65066Ok = false;
            bool[] wasRestored = new bool[_preWriteBawsaq.Count];

            try
            {
                for (int k = 0; k < _preWriteBawsaq.Count; k++)
                {
                    RecordSnapshot orig = _preWriteBawsaq[k];
                    int i = orig.Index;
                    string idErr;
                    if (!VerifyBawsaqIdentityMatchesSnapshot(orig, out idErr))
                    {
                        identityErrors++;
                        WriteLine("ROLLBACK_ERROR(" + source + "): skipped record i=" + i.ToString(CultureInfo.InvariantCulture) + " — " + idErr);
                        continue;
                    }

                    WriteGlobalFloat(FlatField(i, FieldPrice), orig.Price);
                    WriteGlobalFloat(FlatField(i, FieldHigh), orig.High);
                    WriteGlobalFloat(FlatField(i, FieldLow), orig.Low);
                    WriteGlobalFloat(FlatField(i, FieldChange), orig.Change);
                    WriteGlobalFloat(FlatField(i, FieldPctChange), orig.PctChange);
                    WriteGlobalInt(FlatField(i, FieldHistHead), orig.HistHead);
                    for (int j = 0; j < HistoryLength; j++)
                    {
                        WriteGlobalFloat(FlatHistoryItem(i, j), orig.Hist[j]);
                    }
                    wasRestored[k] = true;
                    restored++;
                }

                WriteGlobalInt(GlobalTickerRefresh, _preWriteG65066);
                int g65066ReadBack = ReadGlobalInt(GlobalTickerRefresh);
                g65066Ok = (g65066ReadBack == _preWriteG65066);
                if (!g65066Ok)
                {
                    WriteLine("ROLLBACK_ERROR(" + source + "): G65066 read-back mismatch expected=" +
                        _preWriteG65066.ToString(CultureInfo.InvariantCulture) + " got=" +
                        g65066ReadBack.ToString(CultureInfo.InvariantCulture));
                }

                for (int k = 0; k < _preWriteBawsaq.Count; k++)
                {
                    if (!wasRestored[k])
                    {
                        continue;
                    }
                    RecordSnapshot orig = _preWriteBawsaq[k];
                    string rbErr;
                    if (VerifyRestoredBawsaqRecord(orig, out rbErr))
                    {
                        readbackOk++;
                    }
                    else
                    {
                        readbackErrors++;
                        WriteLine("ROLLBACK_READBACK_ERROR(" + source + "): " + rbErr);
                    }
                }
            }
            catch (Exception ex)
            {
                _state = InitState.Error;
                WriteLine("ROLLBACK_EXCEPTION(" + source + "): " + Sanitize(ex.Message) +
                    " — WARNING: PARTIAL_OR_UNVERIFIED_ARRAY_STATE! DO NOT SAVE GAME and restart GTA5_Enhanced.exe!");
                return false;
            }

            bool allOk = (identityErrors == 0 && readbackErrors == 0 &&
                restored == _preWriteBawsaq.Count && readbackOk == _preWriteBawsaq.Count && g65066Ok);
            if (allOk)
            {
                WriteLine("ROLLBACK_DONE(" + source + "): restored=" + restored.ToString(CultureInfo.InvariantCulture) +
                    "/" + _preWriteBawsaq.Count.ToString(CultureInfo.InvariantCulture) +
                    " readback_ok=" + readbackOk.ToString(CultureInfo.InvariantCulture) +
                    "/" + _preWriteBawsaq.Count.ToString(CultureInfo.InvariantCulture) +
                    " G65066=" + _preWriteG65066.ToString(CultureInfo.InvariantCulture));
                return true;
            }

            _state = InitState.Error;
            WriteLine("ROLLBACK_FAILED(" + source + "): restored=" + restored.ToString(CultureInfo.InvariantCulture) +
                "/" + _preWriteBawsaq.Count.ToString(CultureInfo.InvariantCulture) +
                " identity_errors=" + identityErrors.ToString(CultureInfo.InvariantCulture) +
                " readback_ok=" + readbackOk.ToString(CultureInfo.InvariantCulture) +
                " readback_errors=" + readbackErrors.ToString(CultureInfo.InvariantCulture) +
                " g65066_ok=" + g65066Ok.ToString(CultureInfo.InvariantCulture) +
                " — WARNING: PARTIAL_OR_UNVERIFIED_ARRAY_STATE! DO NOT SAVE GAME and restart GTA5_Enhanced.exe!");
            return false;
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_state == InitState.Waiting)
            {
                ExecuteInitialization("AUTO");
                return;
            }

            if (_state == InitState.Success)
            {
                DateTime now = DateTime.UtcNow;
                if ((now - _lastStabilityCheckUtc).TotalSeconds >= StabilityVerifyIntervalSeconds)
                {
                    _lastStabilityCheckUtc = now;
                    int ok = 0;
                    if (_preWriteBawsaq != null)
                    {
                        for (int k = 0; k < _preWriteBawsaq.Count; k++)
                        {
                            RecordSnapshot snap = _preWriteBawsaq[k];
                            string err;
                            if (VerifySingleBawsaqRecord(snap.Index, snap, ExpectedA1Price(snap.LocalIndex), out err))
                            {
                                ok++;
                            }
                        }
                    }
                    int lcnIdErr;
                    int lcnDeltas;
                    string lcnErr;
                    bool lcnOk = VerifyLcnAgainstSnapshot(_preWriteLcn, false, out lcnIdErr, out lcnDeltas, out lcnErr);
                    WriteLine("STABILITY_HEARTBEAT(read-only): bawsaq_ok=" + ok.ToString(CultureInfo.InvariantCulture) +
                        "/39 lcn_identity_ok=" + lcnOk.ToString(CultureInfo.InvariantCulture) +
                        " lcn_quote_deltas=" + lcnDeltas.ToString(CultureInfo.InvariantCulture) +
                        " G65064=" + ReadGlobalInt(GlobalStockInitBusy).ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        private void OnKeyDown(object sender, WinForms.KeyEventArgs e)
        {
            DateTime now = DateTime.UtcNow;
            if ((now - _lastManualUtc).TotalMilliseconds < ManualDebounceMs)
            {
                return;
            }

            if (e.KeyCode == WinForms.Keys.F11)
            {
                _lastManualUtc = now;
                if (e.Shift)
                {
                    if (_state == InitState.Error)
                    {
                        WriteLine("MANUAL_SHIFT_F11: ignored while in Error state");
                        return;
                    }
                    ExecuteInitialization("MANUAL_IDEMPOTENT_SHIFT_F11");
                }
                else
                {
                    DumpAllBawsaqReadBack("MANUAL_F11");
                }
            }
            else if (e.KeyCode == WinForms.Keys.F12)
            {
                _lastManualUtc = now;
                if (RollbackToPreWriteSnapshot("MANUAL_F12"))
                {
                    _state = InitState.RolledBack;
                    WriteLine("STATE_SET: RolledBack (F12)");
                }
            }
        }

        private void OnAborted(object sender, EventArgs e)
        {
            WriteLine("ABORTED");
        }
    }
}
