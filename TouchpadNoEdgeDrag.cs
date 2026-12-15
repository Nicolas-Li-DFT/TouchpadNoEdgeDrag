// TouchpadNoEdgeDrag: Blocks Windows Precision Touchpad kernel edge-drag continuation (PTPElasticDragMode).
// Build: C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /optimize+ /out:TouchpadNoEdgeDrag.exe TouchpadNoEdgeDrag.cs
// Flags: --self-test (run unit checks and exit), --log (print live HID/hook diagnostics to console)

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TouchpadNoEdgeDrag
{
    internal sealed class ContactState
    {
        public int X;
        public int Y;
        public int AnchorX;
        public int AnchorY;
        public int LatchX;
        public int LatchY;
        public long LastSeenMs;
    }

    // Core pure decision logic, separated so --self-test can verify every edge case without hardware.
    internal sealed class EdgeDragFilter
    {
        public double EdgeRatio = 0.16;      // 16% margin on each side (~18mm X, ~11mm Y on 112x67mm pad)
        public int MoveThreshold = 10;       // ~0.32mm normal movement threshold before latching
        public int InwardBreakout = 18;      // ~0.57mm inward pull needed to unlatch once parked at edge
        public int TangentialBreakout = 34;  // ~1.08mm sideways move needed to unlatch while parked at edge
        public long MoveGraceMs = 18;        // ~2 HID frames at 125Hz; cuts post-stop drift ticks immediately
        public long IdleExpiryMs = 300;      // clear stale contacts when button is NOT held

        private readonly Dictionary<uint, ContactState> _contacts = new Dictionary<uint, ContactState>();
        private int _minX, _maxX = 1000, _minY, _maxY = 1000;
        private long _lastRealMoveMs = -10000;
        private long _lastHidMs = -10000;
        private bool _latched;

        public long BlockedCount { get; private set; }
        public int ActiveContactCount { get { return _contacts.Count; } }
        public bool IsLatched { get { return _latched; } }

        public void SetBounds(int minX, int maxX, int minY, int maxY)
        {
            if (maxX > minX) { _minX = minX; _maxX = maxX; }
            if (maxY > minY) { _minY = minY; _maxY = maxY; }
        }

        private void GetMargins(out int marginX, out int marginY)
        {
            marginX = (int)((_maxX - _minX) * EdgeRatio);
            marginY = (int)((_maxY - _minY) * EdgeRatio);
        }

        private bool IsContactInEdge(ContactState c, out bool nearLeft, out bool nearRight, out bool nearTop, out bool nearBottom)
        {
            int mx, my;
            GetMargins(out mx, out my);
            nearLeft = c.X <= _minX + mx;
            nearRight = c.X >= _maxX - mx;
            nearTop = c.Y <= _minY + my;
            nearBottom = c.Y >= _maxY - my;
            return nearLeft || nearRight || nearTop || nearBottom;
        }

        public void OnContact(uint id, bool tipDown, int x, int y, long nowMs)
        {
            _lastHidMs = nowMs;
            if (!tipDown)
            {
                _contacts.Remove(id);
                if (_contacts.Count == 0) _latched = false;
                return;
            }

            ContactState c;
            if (!_contacts.TryGetValue(id, out c))
            {
                c = new ContactState { X = x, Y = y, AnchorX = x, AnchorY = y, LatchX = x, LatchY = y, LastSeenMs = nowMs };
                _contacts[id] = c;
                return;
            }

            c.X = x;
            c.Y = y;
            c.LastSeenMs = nowMs;

            bool nearLeft, nearRight, nearTop, nearBottom;
            bool inEdge = IsContactInEdge(c, out nearLeft, out nearRight, out nearTop, out nearBottom);

            if (_latched)
            {
                int ldx = x - c.LatchX;
                int ldy = y - c.LatchY;
                bool brokeOut = false;

                if (!inEdge)
                {
                    // Center contact (e.g. index finger in two-finger click-drag) unlatches easily
                    brokeOut = Math.Abs(ldx) >= MoveThreshold || Math.Abs(ldy) >= MoveThreshold;
                }
                else
                {
                    // One-way ratchet: let bezel squish advance the wall anchor without unlatching,
                    // so pulling back inward unlatches cleanly from the finger's actual resting spot.
                    if (nearRight && x > c.LatchX) c.LatchX = x;
                    if (nearLeft && x < c.LatchX) c.LatchX = x;
                    if (nearBottom && y > c.LatchY) c.LatchY = y;
                    if (nearTop && y < c.LatchY) c.LatchY = y;
                    ldx = x - c.LatchX;
                    ldy = y - c.LatchY;

                    bool inwardX = (nearRight && ldx <= -InwardBreakout) || (nearLeft && ldx >= InwardBreakout);
                    bool inwardY = (nearBottom && ldy <= -InwardBreakout) || (nearTop && ldy >= InwardBreakout);
                    bool sideX = !nearLeft && !nearRight && Math.Abs(ldx) >= TangentialBreakout;
                    bool sideY = !nearTop && !nearBottom && Math.Abs(ldy) >= TangentialBreakout;
                    brokeOut = inwardX || inwardY || sideX || sideY;
                }

                if (brokeOut)
                {
                    _latched = false;
                    c.AnchorX = x;
                    c.AnchorY = y;
                    _lastRealMoveMs = nowMs;
                }
                return;
            }

            int effDx = Math.Abs(x - c.AnchorX);
            int effDy = Math.Abs(y - c.AnchorY);
            if (effDx > MoveThreshold || effDy > MoveThreshold)
            {
                c.AnchorX = x;
                c.AnchorY = y;
                _lastRealMoveMs = nowMs;
            }
        }

        public void PruneIfIdle(bool dragButtonDown, long nowMs)
        {
            if (!dragButtonDown)
            {
                _latched = false;
                if (_contacts.Count > 0 && (nowMs - _lastHidMs) > IdleExpiryMs)
                    _contacts.Clear();
            }
        }

        public bool AnyContactInEdgeZone()
        {
            foreach (var c in _contacts.Values)
            {
                bool l, r, t, b;
                if (IsContactInEdge(c, out l, out r, out t, out b))
                    return true;
            }
            return false;
        }

        public bool ShouldBlockMouseMove(bool enabled, bool dragButtonDown, long nowMs)
        {
            PruneIfIdle(dragButtonDown, nowMs);
            if (!enabled || !dragButtonDown || _contacts.Count == 0)
            {
                _latched = false;
                return false;
            }

            if (!AnyContactInEdgeZone())
            {
                _latched = false;
                return false;
            }

            if (_latched)
            {
                BlockedCount++;
                return true;
            }

            if ((nowMs - _lastRealMoveMs) <= MoveGraceMs)
                return false;

            // Enter directional edge latch: snapshot every contact's parked position
            _latched = true;
            foreach (var c in _contacts.Values)
            {
                c.LatchX = c.X;
                c.LatchY = c.Y;
            }
            BlockedCount++;
            return true;
        }

        public static void RunSelfTest()
        {
            var f = new EdgeDragFilter();
            f.SetBounds(0, 3520, 0, 2105);

            // 1. External mouse drag (no touchpad contacts) must NEVER be blocked
            Assert(!f.ShouldBlockMouseMove(true, true, 1000), "external mouse drag should pass");

            // 2. Center drag with stationary finger must NOT be blocked
            f.OnContact(0, true, 1760, 1050, 1100);
            Assert(!f.ShouldBlockMouseMove(true, true, 1300), "center stationary drag should pass");

            // 3. Sliding rapidly into right edge: moving smoothly should pass
            f.OnContact(0, true, 3300, 1050, 1310);
            Assert(!f.ShouldBlockMouseMove(true, true, 1320), "active move into edge should pass");

            // 4. Parked at right edge past MoveGraceMs (18ms): MUST latch & block immediately
            Assert(f.ShouldBlockMouseMove(true, true, 1335), "stationary finger at edge must block after 18ms");
            Assert(f.IsLatched, "must enter edge latch");

            // 5. Fingertip pressure roll/squish deeper into right bezel (+20 counts) or small wobble (+/-12 Y): MUST stay latched & blocked
            f.OnContact(0, true, 3320, 1062, 1360);
            Assert(f.ShouldBlockMouseMove(true, true, 1365), "bezel squish must stay blocked");
            f.OnContact(0, true, 3325, 1045, 1400);
            Assert(f.ShouldBlockMouseMove(true, true, 1405), "edge tremor must stay blocked");

            // 6. Even if firmware stops sending HID packets for 2s while still dragging at edge: MUST keep blocking
            Assert(f.ShouldBlockMouseMove(true, true, 3400), "silent firmware while parked at edge must keep blocking");

            // 7. User intentionally pulls finger inward away from right edge (-25 counts): MUST immediately unlatch
            f.OnContact(0, true, 3295, 1045, 3410);
            Assert(!f.IsLatched, "inward pull must unlatch");
            Assert(!f.ShouldBlockMouseMove(true, true, 3415), "intentional inward move must pass");

            // 8. Two-finger drag (thumb resting at bottom edge + index moving in center): MUST pass when index moves
            f.OnContact(0, false, 3295, 1045, 3500);
            f.OnContact(1, true, 500, 2050, 3510);   // thumb on bottom click area
            f.OnContact(2, true, 1800, 1000, 3510);  // index finger in center
            Assert(f.ShouldBlockMouseMove(true, true, 3540), "stationary two-finger with thumb on edge latches");
            f.OnContact(2, true, 1820, 1000, 3550);  // index moves in center -> immediately unlatches
            Assert(!f.ShouldBlockMouseMove(true, true, 3555), "two-finger drag with moving index must pass");

            // 9. Finger lift & button release clears state so external mouse works immediately
            f.OnContact(1, false, 500, 2050, 3600);
            f.OnContact(2, false, 1820, 1000, 3600);
            Assert(f.ActiveContactCount == 0 && !f.IsLatched, "contacts and latch should clear on tip up");
            Assert(!f.ShouldBlockMouseMove(true, true, 3610), "after lift should pass");

            // 10. Disabled toggle passes everything
            f.OnContact(0, true, 3500, 1000, 4000);
            Assert(!f.ShouldBlockMouseMove(false, true, 4200), "disabled filter must pass");
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception("Self-test failed: " + msg);
        }
    }

    internal sealed class PtpDeviceInfo
    {
        public IntPtr PreparsedData;
        public ushort[] FingerLinkCols;
        public int MinX, MaxX, MinY, MaxY;
    }

    internal sealed class HookForm : Form
    {
        private const int WM_INPUT = 0x00FF;
        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int VK_LBUTTON = 0x01;
        private const int VK_RBUTTON = 0x02;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIDI_PREPARSEDDATA = 0x20000005;
        private const int HIDP_STATUS_SUCCESS = 0x00110000;

        private readonly EdgeDragFilter _filter = new EdgeDragFilter();
        private readonly Dictionary<IntPtr, PtpDeviceInfo> _devices = new Dictionary<IntPtr, PtpDeviceInfo>();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly bool _log;
        private readonly System.IO.StreamWriter _logWriter;
        private readonly NotifyIcon _tray;
        private readonly ToolStripMenuItem _toggleItem;
        private readonly ToolStripMenuItem _statusItem;
        private readonly LowLevelMouseProc _mouseProc;
        private IntPtr _hookHandle = IntPtr.Zero;
        private bool _enabled = true;
        private long _lastLogMs;
        private long _lastMouseLogMs;

        public HookForm(bool log, string logPath)
        {
            _log = log;
            if (_log && !string.IsNullOrEmpty(logPath))
            {
                _logWriter = new System.IO.StreamWriter(logPath, false, System.Text.Encoding.UTF8) { AutoFlush = true };
            }
            ShowInTaskbar = false;
            WindowState = FormWindowState.Minimized;
            FormBorderStyle = FormBorderStyle.None;
            Opacity = 0;

            _toggleItem = new ToolStripMenuItem("已启用：拦截边缘续滑", null, OnToggle) { Checked = true };
            _statusItem = new ToolStripMenuItem("已拦截: 0 次") { Enabled = false };
            var menu = new ContextMenuStrip();
            menu.Items.Add(_toggleItem);
            menu.Items.Add(_statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => Close());
            menu.Opening += (s, e) =>
            {
                _statusItem.Text = string.Format("已拦截: {0} 次 (触点: {1})", _filter.BlockedCount, _filter.ActiveContactCount);
            };

            _tray = new NotifyIcon
            {
                Icon = SystemIcons.Shield,
                Text = "TouchpadNoEdgeDrag (已启用)",
                ContextMenuStrip = menu,
                Visible = true
            };
            _tray.DoubleClick += OnToggle;

            _mouseProc = MouseHookCallback;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            var rid = new RAWINPUTDEVICE
            {
                usUsagePage = 0x0D, // Digitizer
                usUsage = 0x05,     // Touch Pad
                dwFlags = RIDEV_INPUTSINK,
                hwndTarget = Handle
            };
            if (!RegisterRawInputDevices(new[] { rid }, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))))
                throw new InvalidOperationException("RegisterRawInputDevices failed: " + Marshal.GetLastWin32Error());

            using (var proc = Process.GetCurrentProcess())
            using (var mod = proc.MainModule)
            {
                _hookHandle = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(mod.ModuleName), 0);
            }
            if (_hookHandle == IntPtr.Zero)
                throw new InvalidOperationException("SetWindowsHookEx failed: " + Marshal.GetLastWin32Error());

            Log("[Ready] RawInput PTP + WH_MOUSE_LL active. Handle=0x" + Handle.ToString("X"));
        }

        private void Log(string msg)
        {
            if (!_log) return;
            string line = string.Format("[{0,8}ms] {1}", _clock.ElapsedMilliseconds, msg);
            if (_logWriter != null) _logWriter.WriteLine(line);
            else Console.WriteLine(line);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Hide();
        }

        private void OnToggle(object sender, EventArgs e)
        {
            _enabled = !_enabled;
            _toggleItem.Checked = _enabled;
            _toggleItem.Text = _enabled ? "已启用：拦截边缘续滑" : "已暂停（点击恢复）";
            _tray.Text = _enabled ? "TouchpadNoEdgeDrag (已启用)" : "TouchpadNoEdgeDrag (已暂停)";
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_INPUT)
                HandleRawInput(m.LParam);
            base.WndProc(ref m);
        }

        private void HandleRawInput(IntPtr hRawInput)
        {
            uint size = 0;
            uint hdrSize = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
            if (GetRawInputData(hRawInput, RID_INPUT, IntPtr.Zero, ref size, hdrSize) != 0 || size == 0)
                return;

            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (GetRawInputData(hRawInput, RID_INPUT, buf, ref size, hdrSize) != size)
                    return;

                var hdr = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
                if (hdr.dwType != 2) return; // RIM_TYPEHID

                PtpDeviceInfo dev = GetOrLoadDevice(hdr.hDevice);
                if (dev == null) return;

                uint sizeHid = (uint)Marshal.ReadInt32(buf, (int)hdrSize);
                uint count = (uint)Marshal.ReadInt32(buf, (int)hdrSize + 4);
                IntPtr dataPtr = IntPtr.Add(buf, (int)hdrSize + 8);
                long now = _clock.ElapsedMilliseconds;

                for (uint r = 0; r < count; r++)
                {
                    IntPtr reportPtr = IntPtr.Add(dataPtr, (int)(r * sizeHid));
                    foreach (ushort col in dev.FingerLinkCols)
                    {
                        uint cid, x, y;
                        int stCid = HidP_GetUsageValue(0, 0x0D, col, 0x51, out cid, dev.PreparsedData, reportPtr, sizeHid);
                        int stX = HidP_GetUsageValue(0, 0x01, col, 0x30, out x, dev.PreparsedData, reportPtr, sizeHid);
                        int stY = HidP_GetUsageValue(0, 0x01, col, 0x31, out y, dev.PreparsedData, reportPtr, sizeHid);
                        if (stCid != HIDP_STATUS_SUCCESS || stX != HIDP_STATUS_SUCCESS || stY != HIDP_STATUS_SUCCESS)
                        {
                            if (_log && (now - _lastLogMs > 200))
                            {
                                _lastLogMs = now;
                                Log(string.Format("HID parse err col={0} stCid=0x{1:X} stX=0x{2:X} stY=0x{3:X} sz={4}", col, stCid, stX, stY, sizeHid));
                            }
                            continue;
                        }

                        ushort[] usages = new ushort[8];
                        uint uLen = (uint)usages.Length;
                        bool tipDown = false;
                        int stU = HidP_GetUsages(0, 0x0D, col, usages, ref uLen, dev.PreparsedData, reportPtr, sizeHid);
                        if (stU == HIDP_STATUS_SUCCESS)
                        {
                            for (int i = 0; i < uLen; i++)
                                if (usages[i] == 0x42) { tipDown = true; break; }
                        }

                        _filter.OnContact(cid, tipDown, (int)x, (int)y, now);
                        if (_log && (now - _lastLogMs > 60 || !tipDown))
                        {
                            _lastLogMs = now;
                            Log(string.Format("HID id={0} tip={1} ({2},{3}) edge={4} cnt={5} stU=0x{6:X}", cid, tipDown ? 1 : 0, x, y, _filter.AnyContactInEdgeZone(), _filter.ActiveContactCount, stU));
                        }
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }

        private PtpDeviceInfo GetOrLoadDevice(IntPtr hDevice)
        {
            PtpDeviceInfo info;
            if (_devices.TryGetValue(hDevice, out info)) return info;

            uint ppSize = 0;
            if (GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, IntPtr.Zero, ref ppSize) != 0 || ppSize == 0)
                return null;

            IntPtr pp = Marshal.AllocHGlobal((int)ppSize);
            if (GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, pp, ref ppSize) == uint.MaxValue)
            {
                Marshal.FreeHGlobal(pp);
                return null;
            }

            HIDP_CAPS caps;
            if (HidP_GetCaps(pp, out caps) != HIDP_STATUS_SUCCESS || caps.NumberInputValueCaps == 0)
            {
                Marshal.FreeHGlobal(pp);
                return null;
            }

            ushort vcLen = caps.NumberInputValueCaps;
            var vcs = new HIDP_VALUE_CAPS[vcLen];
            HidP_GetValueCaps(0, vcs, ref vcLen, pp);

            var cols = new HashSet<ushort>();
            int minX = 0, maxX = 0, minY = 0, maxY = 0;
            foreach (var v in vcs)
            {
                if (v.UsagePage == 0x01 && v.UsageMin == 0x30) { cols.Add(v.LinkCollection); minX = v.LogicalMin; maxX = v.LogicalMax; }
                if (v.UsagePage == 0x01 && v.UsageMin == 0x31) { cols.Add(v.LinkCollection); minY = v.LogicalMin; maxY = v.LogicalMax; }
            }

            if (cols.Count == 0)
            {
                Marshal.FreeHGlobal(pp);
                return null;
            }

            var arr = new ushort[cols.Count];
            cols.CopyTo(arr);
            info = new PtpDeviceInfo { PreparsedData = pp, FingerLinkCols = arr, MinX = minX, MaxX = maxX, MinY = minY, MaxY = maxY };
            _devices[hDevice] = info;
            _filter.SetBounds(minX, maxX, minY, maxY);
            Log(string.Format("[Device] X=[{0}..{1}] Y=[{2}..{3}] LinkCols={4}", minX, maxX, minY, maxY, arr.Length));
            return info;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (_log && (msg == 0x0201 || msg == 0x0202))
                {
                    var ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    Log(string.Format("MOUSE msg=0x{0:X} pt=({1},{2}) flags=0x{3:X} extra=0x{4:X} cnt={5}", msg, ms.x, ms.y, ms.flags, ms.dwExtraInfo.ToInt64(), _filter.ActiveContactCount));
                }
                if (msg == WM_MOUSEMOVE)
                {
                    long now = _clock.ElapsedMilliseconds;
                    bool dragDown = ((GetAsyncKeyState(VK_LBUTTON) | GetAsyncKeyState(VK_RBUTTON)) & 0x8000) != 0;
                    bool blocked = _filter.ShouldBlockMouseMove(_enabled, dragDown, now);
                    if (_log && dragDown && (blocked || (now - _lastMouseLogMs > 60)))
                    {
                        _lastMouseLogMs = now;
                        var ms = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                        Log(string.Format("MOVE pt=({0},{1}) flags=0x{2:X} extra=0x{3:X} cnt={4} edge={5} blocked={6}", ms.x, ms.y, ms.flags, ms.dwExtraInfo.ToInt64(), _filter.ActiveContactCount, _filter.AnyContactInEdgeZone(), blocked));
                    }
                    if (blocked)
                        return (IntPtr)1;
                }
            }
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        protected override void Dispose(bool disposing)
        {
            if (_hookHandle != IntPtr.Zero) { UnhookWindowsHookEx(_hookHandle); _hookHandle = IntPtr.Zero; }
            foreach (var d in _devices.Values) Marshal.FreeHGlobal(d.PreparsedData);
            _devices.Clear();
            if (disposing && _logWriter != null) { _logWriter.Dispose(); }
            if (disposing && _tray != null) { _tray.Visible = false; _tray.Dispose(); }
            base.Dispose(disposing);
        }

        #region Win32 Interop
        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE { public ushort usUsagePage, usUsage; public uint dwFlags; public IntPtr hwndTarget; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER { public uint dwType, dwSize; public IntPtr hDevice, wParam; }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
            public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_VALUE_CAPS
        {
            public ushort UsagePage; public byte ReportID; [MarshalAs(UnmanagedType.U1)] public bool IsAlias;
            public ushort BitField, LinkCollection, LinkUsage, LinkUsagePage;
            [MarshalAs(UnmanagedType.U1)] public bool IsRange, IsStringRange, IsDesignatorRange, IsAbsolute, HasNull;
            public byte Reserved; public ushort BitSize, ReportCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)] public ushort[] Reserved2;
            public uint UnitsExp, Units;
            public int LogicalMin, LogicalMax, PhysicalMin, PhysicalMax;
            public ushort UsageMin, UsageMax, StringMin, StringMax, DesignatorMin, DesignatorMax, DataIndexMin, DataIndexMax;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

        [DllImport("hid.dll")]
        private static extern int HidP_GetValueCaps(int reportType, [Out] HIDP_VALUE_CAPS[] valueCaps, ref ushort valueCapsLength, IntPtr preparsedData);

        [DllImport("hid.dll")]
        private static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage, out uint usageValue, IntPtr preparsedData, IntPtr report, uint reportLength);

        [DllImport("hid.dll")]
        private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection, [Out] ushort[] usageList, ref uint usageLength, IntPtr preparsedData, IntPtr report, uint reportLength);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);
        #endregion

        [STAThread]
        public static int Main(string[] args)
        {
            bool selfTest = false, log = false;
            string logPath = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--self-test") selfTest = true;
                if (args[i] == "--log") log = true;
                if (args[i] == "--diag") { log = true; logPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "diag.log"); }
            }

            if (selfTest)
            {
                AttachConsole(-1);
                EdgeDragFilter.RunSelfTest();
                Console.WriteLine("SELF-TEST PASSED");
                return 0;
            }

            if (log && logPath == null) AttachConsole(-1);

            bool created;
            using (var mutex = new System.Threading.Mutex(true, "TouchpadNoEdgeDrag_SingleInstance", out created))
            {
                if (!created) return 0;
                Application.EnableVisualStyles();
                Application.Run(new HookForm(log, logPath));
                return 0;
            }
        }
    }
}
