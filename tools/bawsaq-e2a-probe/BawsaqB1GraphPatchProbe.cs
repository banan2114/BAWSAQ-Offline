// ---------------------------------------------------------------------------
// BawsaqB1GraphPatchProbe — RAM-only, manually armed B1 graph patch
// Target: GTA V Enhanced 2.0.1158.16, SHVDNE v1.1.0.6, .NET Framework 4.8
// No patching on load. Ctrl+Shift+F5=scan, F6=apply, F7=verify, F8=rollback.
// All writes are compare-before-write, temporary-protection, read-back verified.
// ---------------------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using GTA;
using GTA.Native;
using WinForms = System.Windows.Forms;

namespace BawsaqE2aThreadProbe
{
    public sealed class BawsaqB1GraphPatchProbe : Script
    {
        private const string PluginVersion = "1.0.0";
        private const string TargetProcess = "GTA5_Enhanced";
        private const string TargetVersionToken = "1158.16";
        private const int HashAppInternet = 0x6A172273;
        private const int TickIntervalMs = 250;
        private const int DebounceMs = 900;
        private const int ChunkSize = 1024 * 1024;
        private const ulong MaxScanBytes = 16UL * 1024UL * 1024UL * 1024UL;

        private static readonly byte[] Signature9487 = Hex(
            "38 01 52 23 E0 34 24 41 08 71 57 0E 00 38 00 38 01 26 25 26 5D 4A EE 2F 55 0B 00 38 00 38 01 26 25 26 5D B7 EC 2F");
        private static readonly byte[] Signature9491 = Hex(
            "2D 04 0A 00 00 38 01 52 23 E0 34 24 41 08 56 0F 00 38 00 38 01 38 02 38 03 5D B7 EC 2F 2E 04 00");
        private static readonly byte[] OriginalSite1 = Hex("57 0E 00");
        private static readonly byte[] PatchSite1 = Hex("2B 2B 00");
        private static readonly byte[] OriginalSite2 = Hex("41 08");
        private static readonly byte[] PatchSite2 = Hex("2B 71");
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly object _sync = new object();
        private readonly List<ulong> _hits9487 = new List<ulong>();
        private readonly List<ulong> _hits9491 = new List<ulong>();
        private string _logPath;
        private DateTime _lastHotkeyUtc = DateTime.MinValue;
        private bool _scanRunning;
        private bool _scanComplete;
        private bool _scanSafe;
        private bool _applied;
        private IntPtr _site1;
        private IntPtr _site2;
        private string _scanError;

        public BawsaqB1GraphPatchProbe()
        {
            Interval = TickIntervalMs;
            KeyDown += OnKeyDown;
            Aborted += OnAborted;
            _logPath = ResolveLogPath();
            WriteLine("============================================================");
            WriteLine("bawsaq-b1-graph-patch-probe v" + PluginVersion);
            WriteLine("mode=RAM-ONLY; NO AUTOMATIC PATCHING");
            WriteLine("hotkeys: Ctrl+Shift+F5=scan, F6=apply, F7=verify, F8=rollback");
            WriteLine("target=GTA V Enhanced 2.0.1158.16 / appinternet1.ysc / page 191");
            WriteLine("log_path=" + _logPath);
            WriteRuntimeInfo();
            WriteLine("============================================================");
        }

        private string ResolveLogPath()
        {
            try
            {
                string dir = Path.GetDirectoryName(Filename);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    string path = Path.Combine(dir, "bawsaq-b1-graph-patch-probe.log");
                    File.AppendAllText(path, string.Empty, Utf8NoBom);
                    return path;
                }
            }
            catch (Exception)
            {
            }
            return Path.Combine(Path.GetTempPath(), "bawsaq-b1-graph-patch-probe.log");
        }

        private void WriteLine(string message)
        {
            string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "] " + message;
            try { File.AppendAllText(_logPath, line + Environment.NewLine, Utf8NoBom); }
            catch (Exception) { }
        }

        private static string Ptr(IntPtr value)
        {
            return "0x" + unchecked((ulong)value.ToInt64()).ToString("X", CultureInfo.InvariantCulture);
        }

        private static byte[] Hex(string value)
        {
            string[] parts = value.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            byte[] result = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++)
                result[i] = byte.Parse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return result;
        }

        private static string Bytes(byte[] value)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < value.Length; i++)
            {
                if (i != 0) sb.Append(' ');
                sb.Append(value[i].ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private void WriteRuntimeInfo()
        {
            try
            {
                Assembly asm = typeof(Script).Assembly;
                WriteLine("shvdne_assembly=" + asm.FullName);
                WriteLine("game_process=" + Process.GetCurrentProcess().ProcessName);
                WriteLine("game_file_version=" + Convert.ToString(Game.FileVersion, CultureInfo.InvariantCulture));
                WriteLine("game_is_enhanced=" + Game.isEnhanced.ToString(CultureInfo.InvariantCulture));
                WriteLine("process_64bit=" + Environment.Is64BitProcess.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                WriteLine("runtime_info_error=" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static string ValidateRuntime()
        {
            if (!Environment.Is64BitProcess) return "process is not 64-bit";
            if (!string.Equals(Process.GetCurrentProcess().ProcessName, TargetProcess, StringComparison.OrdinalIgnoreCase))
                return "wrong process name";
            if (!Game.isEnhanced) return "Game.isEnhanced is false";
            string version = Convert.ToString(Game.FileVersion, CultureInfo.InvariantCulture);
            if (version == null || version.IndexOf(TargetVersionToken, StringComparison.OrdinalIgnoreCase) < 0)
                return "game version does not contain " + TargetVersionToken + " (reported " + version + ")";
            return null;
        }

        private static int AppInternetThreadCount()
        {
            return Function.Call<int>(Hash.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH, HashAppInternet);
        }

        private void OnKeyDown(object sender, WinForms.KeyEventArgs e)
        {
            if (!e.Control || !e.Shift) return;
            DateTime now = DateTime.UtcNow;
            if ((now - _lastHotkeyUtc).TotalMilliseconds < DebounceMs) return;

            if (e.KeyCode == WinForms.Keys.F5) { _lastHotkeyUtc = now; StartScan(); }
            else if (e.KeyCode == WinForms.Keys.F6) { _lastHotkeyUtc = now; ApplyPatches(); }
            else if (e.KeyCode == WinForms.Keys.F7) { _lastHotkeyUtc = now; VerifyPatches(); }
            else if (e.KeyCode == WinForms.Keys.F8) { _lastHotkeyUtc = now; Rollback("MANUAL"); }
        }

        private void StartScan()
        {
            lock (_sync)
            {
                if (_scanRunning) { WriteLine("SCAN ignored: previous scan is still running"); return; }
                if (_applied) { WriteLine("SCAN_REFUSED: patches are active; verify or roll back before scanning again"); return; }
                _scanRunning = true;
                _scanComplete = false;
                _scanSafe = false;
                _scanError = null;
                _site1 = IntPtr.Zero;
                _site2 = IntPtr.Zero;
                _hits9487.Clear();
                _hits9491.Clear();
            }

            string runtimeError = ValidateRuntime();
            if (runtimeError != null)
            {
                lock (_sync) _scanRunning = false;
                WriteLine("PREFLIGHT_FAIL: " + runtimeError);
                return;
            }

            WriteLine("SCAN_START: read-only process-memory scan; no bytes will be written");
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                ScanResult result;
                try { result = ScanProcessMemory(); }
                catch (Exception ex)
                {
                    result = new ScanResult();
                    result.Error = ex.GetType().Name + ": " + ex.Message;
                }

                lock (_sync)
                {
                    _scanRunning = false;
                    _scanComplete = true;
                    _scanSafe = result.Safe;
                    _scanError = result.Error;
                    if (_scanSafe) { _site1 = result.Site1; _site2 = result.Site2; }
                }

                WriteLine("SCAN_RESULT: safe=" + result.Safe.ToString(CultureInfo.InvariantCulture) +
                    " complete=" + result.Complete.ToString(CultureInfo.InvariantCulture) +
                    " bytes_scanned=" + result.BytesScanned.ToString(CultureInfo.InvariantCulture) +
                    " regions_scanned=" + result.RegionsScanned.ToString(CultureInfo.InvariantCulture));
                WriteLine("  sig_func9487_count=" + result.Hits9487.ToString(CultureInfo.InvariantCulture) +
                    " sig_func9491_count=" + result.Hits9491.ToString(CultureInfo.InvariantCulture));
                if (result.Site1 != IntPtr.Zero)
                    WriteLine("  site1=" + Ptr(result.Site1) + " original=" + Bytes(ReadBytes(result.Site1, OriginalSite1.Length)));
                if (result.Site2 != IntPtr.Zero)
                    WriteLine("  site2=" + Ptr(result.Site2) + " original=" + Bytes(ReadBytes(result.Site2, OriginalSite2.Length)));
                if (!string.IsNullOrEmpty(result.Error)) WriteLine("SCAN_DETAIL: " + result.Error);
                if (result.Safe)
                    WriteLine("PREFLIGHT_PASS: both unique signatures found on the same loaded code page; Ctrl+Shift+F6 is armed");
                else
                    WriteLine("PREFLIGHT_FAIL: no patch action is armed");
            });
        }

        private sealed class ScanResult
        {
            public bool Safe;
            public bool Complete;
            public IntPtr Site1;
            public IntPtr Site2;
            public int Hits9487;
            public int Hits9491;
            public ulong BytesScanned;
            public int RegionsScanned;
            public string Error;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SystemInfo
        {
            public ushort ProcessorArchitecture;
            public ushort Reserved;
            public uint PageSize;
            public IntPtr MinimumApplicationAddress;
            public IntPtr MaximumApplicationAddress;
            public UIntPtr ActiveProcessorMask;
            public uint NumberOfProcessors;
            public uint ProcessorType;
            public uint AllocationGranularity;
            public ushort ProcessorLevel;
            public ushort ProcessorRevision;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryBasicInformation
        {
            public IntPtr BaseAddress;
            public IntPtr AllocationBase;
            public uint AllocationProtect;
            public ushort PartitionId;
            public UIntPtr RegionSize;
            public uint State;
            public uint Protect;
            public uint Type;
        }

        private const uint MemCommit = 0x1000;
        private const uint MemImage = 0x1000000;
        private const uint PageReadOnly = 0x02;
        private const uint PageReadWrite = 0x04;
        private const uint PageWriteCopy = 0x08;
        private const uint PageExecuteRead = 0x20;
        private const uint PageExecuteReadWrite = 0x40;
        private const uint PageExecuteWriteCopy = 0x80;
        private const uint PageGuard = 0x100;
        private const uint PageExecuteReadWriteProtect = 0x40;

        [DllImport("kernel32.dll")]
        private static extern void GetSystemInfo(out SystemInfo info);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern UIntPtr VirtualQuery(IntPtr address, out MemoryBasicInformation info, UIntPtr length);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtect(IntPtr address, UIntPtr size, uint newProtect, out uint oldProtect);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, UIntPtr size);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        private static bool IsReadable(uint protect)
        {
            if ((protect & PageGuard) != 0) return false;
            uint p = protect & 0xFF;
            return p == PageReadOnly || p == PageReadWrite || p == PageWriteCopy ||
                   p == PageExecuteRead || p == PageExecuteReadWrite || p == PageExecuteWriteCopy;
        }

        private static bool IsExcludedRange(ulong address, int length, ulong[] starts, ulong[] ends)
        {
            ulong end = address + (ulong)length;
            for (int i = 0; i < starts.Length; i++)
                if (address < ends[i] && end > starts[i]) return true;
            return false;
        }

        private static void AddHit(List<ulong> hits, ulong address, int length, ulong[] excludedStarts, ulong[] excludedEnds)
        {
            if (IsExcludedRange(address, length, excludedStarts, excludedEnds)) return;
            for (int i = 0; i < hits.Count; i++) if (hits[i] == address) return;
            hits.Add(address);
        }

        private static void FindInBuffer(byte[] buffer, int validLength, ulong sourceBase,
            byte[] pattern, List<ulong> hits, ulong[] excludedStarts, ulong[] excludedEnds)
        {
            int last = validLength - pattern.Length;
            for (int i = 0; i <= last; i++)
            {
                int j = 0;
                while (j < pattern.Length && buffer[i + j] == pattern[j]) j++;
                if (j == pattern.Length)
                    AddHit(hits, sourceBase + (ulong)i, pattern.Length, excludedStarts, excludedEnds);
            }
        }

        private ScanResult ScanProcessMemory()
        {
            ScanResult result = new ScanResult();
            byte[] buffer = new byte[ChunkSize + Math.Max(Signature9487.Length, Signature9491.Length)];
            GCHandle bufferPin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            GCHandle sig1Pin = GCHandle.Alloc(Signature9487, GCHandleType.Pinned);
            GCHandle sig2Pin = GCHandle.Alloc(Signature9491, GCHandleType.Pinned);
            try
            {
                ulong bufferStart = unchecked((ulong)bufferPin.AddrOfPinnedObject().ToInt64());
                ulong sig1Start = unchecked((ulong)sig1Pin.AddrOfPinnedObject().ToInt64());
                ulong sig2Start = unchecked((ulong)sig2Pin.AddrOfPinnedObject().ToInt64());
                ulong[] excludedStarts = new ulong[] { bufferStart, sig1Start, sig2Start };
                ulong[] excludedEnds = new ulong[] {
                    bufferStart + (ulong)buffer.Length,
                    sig1Start + (ulong)Signature9487.Length,
                    sig2Start + (ulong)Signature9491.Length
                };

                SystemInfo systemInfo;
                GetSystemInfo(out systemInfo);
                ulong cursor = unchecked((ulong)systemInfo.MinimumApplicationAddress.ToInt64());
                ulong maxAddress = unchecked((ulong)systemInfo.MaximumApplicationAddress.ToInt64());
                int carryLength = 0;
                bool capped = false;

                while (cursor < maxAddress)
                {
                    MemoryBasicInformation mbi;
                    UIntPtr queried = VirtualQuery(new IntPtr(unchecked((long)cursor)), out mbi,
                        new UIntPtr((uint)Marshal.SizeOf(typeof(MemoryBasicInformation))));
                    if (queried.ToUInt64() == 0)
                    {
                        cursor += systemInfo.PageSize;
                        continue;
                    }

                    ulong regionBase = unchecked((ulong)mbi.BaseAddress.ToInt64());
                    ulong regionSize = mbi.RegionSize.ToUInt64();
                    ulong regionEnd = regionBase + regionSize;
                    if (regionEnd <= cursor) break;

                    // Script VM pages may be backed by MEM_IMAGE as well as private/mapped allocations.
                    // Scan every committed region that Windows marks readable; the exact paired
                    // signatures + displacement + original-byte checks remain the safety gate.
                    bool eligible = mbi.State == MemCommit && IsReadable(mbi.Protect);
                    if (eligible)
                    {
                        result.RegionsScanned++;
                        ulong position = cursor > regionBase ? cursor : regionBase;
                        carryLength = 0;

                        while (position < regionEnd)
                        {
                            if (result.BytesScanned >= MaxScanBytes) { capped = true; break; }
                            int request = (int)Math.Min((ulong)ChunkSize, regionEnd - position);
                            ulong budget = MaxScanBytes - result.BytesScanned;
                            if ((ulong)request > budget) request = (int)budget;
                            if (request <= 0) { capped = true; break; }

                            if (carryLength > 0)
                                Buffer.BlockCopy(buffer, ChunkSize, buffer, 0, carryLength);

                            Marshal.Copy(new IntPtr(unchecked((long)position)), buffer, carryLength, request);
                            int validLength = carryLength + request;
                            ulong sourceBase = position - (ulong)carryLength;

                            FindInBuffer(buffer, validLength, sourceBase, Signature9487,
                                _hits9487, excludedStarts, excludedEnds);
                            FindInBuffer(buffer, validLength, sourceBase, Signature9491,
                                _hits9491, excludedStarts, excludedEnds);

                            result.BytesScanned += (ulong)request;
                            position += (ulong)request;
                            carryLength = Math.Min(Math.Max(Signature9487.Length, Signature9491.Length) - 1, validLength);
                            Buffer.BlockCopy(buffer, validLength - carryLength, buffer, ChunkSize, carryLength);

                            if (_hits9487.Count > 1 || _hits9491.Count > 1) break;
                        }
                    }

                    if (_hits9487.Count > 1 || _hits9491.Count > 1) break;
                    if (capped) break;
                    cursor = regionEnd;
                }

                result.Hits9487 = _hits9487.Count;
                result.Hits9491 = _hits9491.Count;
                result.Complete = !capped && cursor >= maxAddress;
                if (capped) result.Error = "scan budget reached before the full address space was checked";
                else if (result.Hits9487 != 1 || result.Hits9491 != 1)
                    result.Error = "expected exactly one occurrence of each signature";
                else
                {
                    ulong a = _hits9487[0];
                    ulong b = _hits9491[0];
                    if (b <= a || b - a != 0xAE3UL)
                        result.Error = "signature pair is not at the expected displacement 0xAE3";
                    else if ((a & ~0x3FFFUL) != (b & ~0x3FFFUL))
                        result.Error = "signature pair is not contained in one 16 KiB code page";
                    else
                    {
                        IntPtr site1 = new IntPtr(unchecked((long)(a + 10UL)));
                        IntPtr site2 = new IntPtr(unchecked((long)(b + 12UL)));
                        if (!Equal(ReadBytes(site1, OriginalSite1.Length), OriginalSite1) ||
                            !Equal(ReadBytes(site2, OriginalSite2.Length), OriginalSite2))
                            result.Error = "patch-site bytes do not match B1 manifest originals";
                        else
                        {
                            result.Site1 = site1;
                            result.Site2 = site2;
                            result.Safe = result.Complete;
                            if (!result.Complete && result.Error == null) result.Error = "memory scan was not exhaustive";
                        }
                    }
                }
            }
            finally
            {
                bufferPin.Free();
                sig1Pin.Free();
                sig2Pin.Free();
            }
            return result;
        }

        private static bool Equal(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false;
            return true;
        }

        private static byte[] ReadBytes(IntPtr address, int length)
        {
            byte[] bytes = new byte[length];
            Marshal.Copy(address, bytes, 0, length);
            return bytes;
        }

        private static bool WriteProtected(IntPtr address, byte[] expected, byte[] replacement, out string error)
        {
            error = null;
            byte[] current;
            try { current = ReadBytes(address, expected.Length); }
            catch (Exception ex)
            {
                error = "read-before-write failed: " + ex.GetType().Name + ": " + ex.Message;
                return false;
            }

            if (!Equal(current, expected))
            {
                error = "compare-before-write failed; expected [" + Bytes(expected) + "] got [" + Bytes(current) + "]";
                return false;
            }

            uint oldProtect;
            if (!VirtualProtect(address, new UIntPtr((uint)replacement.Length), PageExecuteReadWriteProtect, out oldProtect))
            {
                error = "VirtualProtect failed, Win32=" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture);
                return false;
            }

            bool wrote = false;
            try
            {
                Marshal.Copy(replacement, 0, address, replacement.Length);
                FlushInstructionCache(GetCurrentProcess(), address, new UIntPtr((uint)replacement.Length));
                wrote = Equal(ReadBytes(address, replacement.Length), replacement);
                if (!wrote) error = "read-back did not match replacement bytes";
            }
            catch (Exception ex)
            {
                error = "write/read-back failed: " + ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                uint ignored;
                if (!VirtualProtect(address, new UIntPtr((uint)replacement.Length), oldProtect, out ignored))
                {
                    if (error == null)
                        error = "failed to restore page protection, Win32=" + Marshal.GetLastWin32Error().ToString(CultureInfo.InvariantCulture);
                    wrote = false;
                }
            }
            return wrote;
        }

        private void ApplyPatches()
        {
            string runtimeError = ValidateRuntime();
            if (runtimeError != null) { WriteLine("APPLY_REFUSED: " + runtimeError); return; }

            lock (_sync)
            {
                if (!_scanComplete || !_scanSafe || _scanRunning)
                {
                    WriteLine("APPLY_REFUSED: successful exhaustive Ctrl+Shift+F5 preflight required; detail=" + (_scanError ?? "not scanned"));
                    return;
                }
                if (_applied) { WriteLine("APPLY_NOOP: B1 patches already marked applied"); return; }
            }

            int running = AppInternetThreadCount();
            if (running != 0)
            {
                WriteLine("APPLY_REFUSED: appinternet active thread count=" + running.ToString(CultureInfo.InvariantCulture) +
                    "; close the in-game Internet browser and retry");
                return;
            }

            IntPtr site1;
            IntPtr site2;
            lock (_sync) { site1 = _site1; site2 = _site2; }

            string error;
            if (!WriteProtected(site1, OriginalSite1, PatchSite1, out error))
            {
                WriteLine("APPLY_FAIL_SITE1: " + error);
                try
                {
                    if (Equal(ReadBytes(site1, PatchSite1.Length), PatchSite1))
                        lock (_sync) _applied = true;
                }
                catch (Exception) { }
                return;
            }

            if (!WriteProtected(site2, OriginalSite2, PatchSite2, out error))
            {
                WriteLine("APPLY_FAIL_SITE2: " + error);
                string rollbackError;
                if (WriteProtected(site1, PatchSite1, OriginalSite1, out rollbackError))
                    WriteLine("AUTO_ROLLBACK_SITE1: restored after site2 failure");
                else
                {
                    lock (_sync)
                    {
                        try
                        {
                            _applied = Equal(ReadBytes(site1, PatchSite1.Length), PatchSite1) ||
                                       Equal(ReadBytes(site2, PatchSite2.Length), PatchSite2);
                        }
                        catch (Exception) { _applied = true; }
                    }
                    WriteLine("CRITICAL_PARTIAL_PATCH: site1 rollback failed: " + rollbackError);
                }
                return;
            }

            lock (_sync) _applied = true;
            WriteLine("APPLY_SUCCESS: site1 [" + Bytes(PatchSite1) + "], site2 [" + Bytes(PatchSite2) + "]");
            WriteLine("RAM_ONLY: process memory changed; no YSC/RPF/save file was written");
        }

        private void VerifyPatches()
        {
            IntPtr site1;
            IntPtr site2;
            bool scanned;
            bool applied;
            lock (_sync)
            {
                scanned = _scanComplete && _scanSafe;
                applied = _applied;
                site1 = _site1;
                site2 = _site2;
            }
            if (!scanned) { WriteLine("VERIFY_FAIL: run Ctrl+Shift+F5 first"); return; }

            byte[] b1 = ReadBytes(site1, PatchSite1.Length);
            byte[] b2 = ReadBytes(site2, PatchSite2.Length);
            bool original = Equal(b1, OriginalSite1) && Equal(b2, OriginalSite2);
            bool patched = Equal(b1, PatchSite1) && Equal(b2, PatchSite2);
            WriteLine("VERIFY: site1=" + Bytes(b1) + " site2=" + Bytes(b2) +
                " original=" + original.ToString(CultureInfo.InvariantCulture) +
                " patched=" + patched.ToString(CultureInfo.InvariantCulture) +
                " applied_flag=" + applied.ToString(CultureInfo.InvariantCulture));
            if (patched) WriteLine("VERIFY_PASS: both B1 sites match manifest replacements");
            else if (original) WriteLine("VERIFY_INFO: both sites remain original; no B1 patch active");
            else WriteLine("VERIFY_FAIL: mixed or unexpected bytes; no automatic overwrite will be attempted");
        }

        private void Rollback(string reason)
        {
            IntPtr site1;
            IntPtr site2;
            bool applied;
            lock (_sync) { applied = _applied; site1 = _site1; site2 = _site2; }
            if (!applied || site1 == IntPtr.Zero || site2 == IntPtr.Zero)
            {
                WriteLine("ROLLBACK_NOOP: no patch applied by this probe");
                return;
            }

            int running;
            try { running = AppInternetThreadCount(); }
            catch (Exception ex)
            {
                WriteLine("ROLLBACK_REFUSED: cannot query appinternet thread count: " + ex.Message);
                return;
            }
            if (running != 0)
            {
                WriteLine("ROLLBACK_REFUSED: appinternet active thread count=" + running.ToString(CultureInfo.InvariantCulture) +
                    "; close the in-game Internet browser and retry");
                return;
            }

            byte[] current1;
            byte[] current2;
            try
            {
                current1 = ReadBytes(site1, PatchSite1.Length);
                current2 = ReadBytes(site2, PatchSite2.Length);
            }
            catch (Exception ex)
            {
                WriteLine("ROLLBACK_REFUSED: cannot read patch sites: " + ex.Message);
                return;
            }

            bool site1Original = Equal(current1, OriginalSite1);
            bool site1Patched = Equal(current1, PatchSite1);
            bool site2Original = Equal(current2, OriginalSite2);
            bool site2Patched = Equal(current2, PatchSite2);
            if ((!site1Original && !site1Patched) || (!site2Original && !site2Patched))
            {
                WriteLine("ROLLBACK_REFUSED: at least one site contains unexpected bytes; no memory was changed");
                WriteLine("  current_site1=" + Bytes(current1) + " current_site2=" + Bytes(current2));
                return;
            }

            string error;
            if (site2Patched && !WriteProtected(site2, PatchSite2, OriginalSite2, out error))
            {
                WriteLine("ROLLBACK_FAIL_SITE2: " + error);
                return;
            }
            if (site1Patched && !WriteProtected(site1, PatchSite1, OriginalSite1, out error))
            {
                WriteLine("ROLLBACK_FAIL_SITE1: " + error);
                WriteLine("PARTIAL_ROLLBACK: site2 may already be original; repeat Ctrl+Shift+F8 to retry safely");
                return;
            }
            lock (_sync) _applied = false;
            WriteLine("ROLLBACK_SUCCESS (" + reason + "): both original byte sequences restored in RAM");
        }

        private void OnAborted(object sender, EventArgs e)
        {
            WriteLine("ABORTED");
            Rollback("SCRIPT_ABORT");
        }
    }
}
