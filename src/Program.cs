using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("AutoTyper")]
[assembly: AssemblyDescription("Standalone SendInput keyboard auto-typer for remote desktops")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace AutoTyperApp
{
    internal static class TextRules
    {
        // Keep LF internally, including for files that only use CR. WinForms expects CRLF.
        internal static string NormalizeNewlines(string text)
        {
            return (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        }

        internal static string ToEditorText(string text)
        {
            return NormalizeNewlines(text).Replace("\n", Environment.NewLine);
        }

        internal static bool IsHanComment(string line)
        {
            string trimmed = line.TrimStart();
            if (!trimmed.StartsWith("#", StringComparison.Ordinal)) return false;

            // Check Han ideographs, including supplementary planes, not all non-ASCII text.
            for (int i = 1; i < trimmed.Length; i++)
            {
                int cp = trimmed[i];
                if (char.IsSurrogatePair(trimmed, i))
                {
                    cp = char.ConvertToUtf32(trimmed, i);
                    i++;
                }
                if (cp == 0x3007 ||
                    (cp >= 0x3400 && cp <= 0x4DBF) || (cp >= 0x4E00 && cp <= 0x9FFF) ||
                    (cp >= 0xF900 && cp <= 0xFAFF) || (cp >= 0x20000 && cp <= 0x2A6DF) ||
                    (cp >= 0x2A700 && cp <= 0x2EE5F) || (cp >= 0x2F800 && cp <= 0x2FA1F) ||
                    (cp >= 0x30000 && cp <= 0x3347F)) return true;
            }
            return false;
        }
    }

    public static class NativeTyper
    {
        public const int INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint WM_INPUTLANGCHANGEREQUEST = 0x0050;
        public const ushort VK_TAB = 0x09;
        public const ushort VK_RETURN = 0x0D;
        public const ushort VK_CAPITAL = 0x14;
        public const ushort VK_ESCAPE = 0x1B;
        public const ushort VK_LSHIFT = 0xA0;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint TOKEN_QUERY = 0x0008;
        public const int TokenElevation = 20;

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public int type;
            public InputUnion u;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TOKEN_ELEVATION
        {
            public uint TokenIsElevated;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern short VkKeyScanExW(char ch, IntPtr dwhkl);

        [DllImport("user32.dll")]
        public static extern uint MapVirtualKeyExW(uint uCode, uint uMapType, IntPtr dwhkl);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr LoadKeyboardLayoutW(string pwszKLID, uint Flags);

        [DllImport("user32.dll")]
        public static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        public static extern short GetKeyState(int nVirtKey);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool GetTokenInformation(IntPtr TokenHandle, int TokenInformationClass, out TOKEN_ELEVATION TokenInformation, int TokenInformationLength, out int ReturnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("winmm.dll")]
        public static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        public static extern uint timeEndPeriod(uint uPeriod);

        public static IntPtr GetUsKeyboardLayout()
        {
            return LoadKeyboardLayoutW("00000409", 0);
        }

        public static bool IsCapsLockOn()
        {
            return (GetKeyState(VK_CAPITAL) & 1) != 0;
        }

        public static bool IsEscapeDown()
        {
            return (GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0;
        }

        public static bool IsCurrentProcessAdmin()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            {
                WindowsPrincipal principal = new WindowsPrincipal(id);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        public static string GetWindowTitle(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero) return "";
            StringBuilder sb = new StringBuilder(512);
            GetWindowTextW(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string GetProcessName(uint pid)
        {
            if (pid == 0) return "";
            try
            {
                return Process.GetProcessById((int)pid).ProcessName;
            }
            catch
            {
                return "(unknown)";
            }
        }

        public static bool IsPidElevatedOrProtected(uint pid, out string detail)
        {
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 5)
                {
                    detail = "ElevatedOrProtected(ACCESS_DENIED)";
                    return true;
                }
                detail = "Unknown(OpenProcessErr=" + err + ")";
                return false;
            }
            try
            {
                IntPtr hToken;
                if (!OpenProcessToken(hProc, TOKEN_QUERY, out hToken))
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == 5)
                    {
                        detail = "ElevatedOrProtected(TokenAccessDenied)";
                        return true;
                    }
                    detail = "Unknown(TokenErr=" + err + ")";
                    return false;
                }
                try
                {
                    TOKEN_ELEVATION elev;
                    int retLen;
                    if (GetTokenInformation(hToken, TokenElevation, out elev, Marshal.SizeOf(typeof(TOKEN_ELEVATION)), out retLen))
                    {
                        bool isElev = elev.TokenIsElevated != 0;
                        detail = isElev ? "Elevated" : "Standard";
                        return isElev;
                    }
                    detail = "Unknown(GetTokenInfoErr=" + Marshal.GetLastWin32Error() + ")";
                    return false;
                }
                finally
                {
                    CloseHandle(hToken);
                }
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        private static uint SendKey(ushort vk, ushort scan, uint flags, out int lastError)
        {
            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_KEYBOARD;
            inputs[0].u.ki.wVk = vk;
            inputs[0].u.ki.wScan = scan;
            inputs[0].u.ki.dwFlags = flags;
            inputs[0].u.ki.time = 0;
            inputs[0].u.ki.dwExtraInfo = IntPtr.Zero;
            uint sent = SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
            lastError = sent == 0 ? Marshal.GetLastWin32Error() : 0;
            return sent;
        }

        public static void ReleaseShift(IntPtr hkl)
        {
            int err;
            ushort shiftScan = (ushort)MapVirtualKeyExW(VK_LSHIFT, 0, hkl);
            if (shiftScan == 0) shiftScan = 0x2A;
            SendKey(VK_LSHIFT, shiftScan, KEYEVENTF_KEYUP, out err);
        }

        private static bool SleepWithCheck(int totalMs, IntPtr targetHwnd, bool abortOnFocusChange, Func<bool> isCancelled, out int abortCode)
        {
            abortCode = 0;
            if (totalMs <= 0) return true;
            int remaining = totalMs;
            while (remaining > 0)
            {
                if ((isCancelled != null && isCancelled()) || IsEscapeDown())
                {
                    abortCode = 4;
                    return false;
                }
                if (abortOnFocusChange && GetForegroundWindow() != targetHwnd)
                {
                    abortCode = 5;
                    return false;
                }
                int chunk = remaining > 15 ? 15 : remaining;
                Thread.Sleep(chunk);
                remaining -= chunk;
            }
            return true;
        }

        public static int TypeText(
            string text,
            IntPtr targetHwnd,
            IntPtr hkl,
            int keyDelayMs,
            int holdMs,
            int shiftDelayMs,
            int enterDelayMs,
            bool abortOnFocusChange,
            bool skipNonAscii,
            Func<bool> isCancelled,
            Action<int, int, int, int> onProgress,
            out int typedChars,
            out int currentLine,
            out int skippedCount,
            out int win32Err)
        {
            typedChars = 0;
            currentLine = 1;
            skippedCount = 0;
            win32Err = 0;

            text = TextRules.NormalizeNewlines(text);
            int totalLines = 1;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n') totalLines++;
            }

            ushort enterScan = (ushort)MapVirtualKeyExW(VK_RETURN, 0, hkl);
            ushort tabScan = (ushort)MapVirtualKeyExW(VK_TAB, 0, hkl);
            ushort shiftScan = (ushort)MapVirtualKeyExW(VK_LSHIFT, 0, hkl);
            if (shiftScan == 0) shiftScan = 0x2A;

            int effectiveShiftDelay = Math.Max(2, shiftDelayMs);
            int effectiveHold = Math.Max(1, holdMs);

            timeBeginPeriod(1);
            try
            {
                try
                {
                    PostMessageW(targetHwnd, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);
                    Thread.Sleep(20);
                }
                catch { }

                for (int idx = 0; idx < text.Length; idx++)
                {
                    if ((isCancelled != null && isCancelled()) || IsEscapeDown())
                    {
                        return 4;
                    }

                    if (abortOnFocusChange && GetForegroundWindow() != targetHwnd)
                    {
                        return 5;
                    }

                    char ch = text[idx];
                    if (ch == '\n')
                    {
                        if (SendKey(VK_RETURN, enterScan, 0, out win32Err) == 0) return 6;
                        if (holdMs > 0) Thread.Sleep(holdMs);
                        if (SendKey(VK_RETURN, enterScan, KEYEVENTF_KEYUP, out win32Err) == 0) return 6;
                        if (enterDelayMs > 0) Thread.Sleep(enterDelayMs);

                        typedChars++;
                        currentLine++;
                        if (onProgress != null) onProgress(typedChars, text.Length, currentLine, totalLines);

                        if ((currentLine % 8) == 0)
                        {
                            int abortCode;
                            int breatherMs = Math.Max(45, enterDelayMs * 2);
                            if (!SleepWithCheck(breatherMs, targetHwnd, abortOnFocusChange, isCancelled, out abortCode))
                            {
                                return abortCode;
                            }
                        }
                        continue;
                    }

                    if (ch == '\t')
                    {
                        if (SendKey(VK_TAB, tabScan, 0, out win32Err) == 0) return 6;
                        if (holdMs > 0) Thread.Sleep(holdMs);
                        if (SendKey(VK_TAB, tabScan, KEYEVENTF_KEYUP, out win32Err) == 0) return 6;
                        if (keyDelayMs > 0) Thread.Sleep(keyDelayMs);

                        typedChars++;
                        if (onProgress != null && (typedChars % 10 == 0))
                        {
                            onProgress(typedChars, text.Length, currentLine, totalLines);
                        }
                        continue;
                    }

                    if (ch > 127 && skipNonAscii)
                    {
                        skippedCount++;
                        typedChars++;
                        continue;
                    }

                    short vkAndShift = VkKeyScanExW(ch, hkl);
                    if (vkAndShift == -1)
                    {
                        skippedCount++;
                        typedChars++;
                        continue;
                    }

                    ushort vk = (ushort)(vkAndShift & 0xFF);
                    int shiftState = (vkAndShift >> 8) & 0xFF;
                    ushort scan = (ushort)MapVirtualKeyExW(vk, 0, hkl);
                    bool needShift = (shiftState & 1) != 0;

                    if (needShift)
                    {
                        if (SendKey(VK_LSHIFT, shiftScan, 0, out win32Err) == 0) return 6;
                        Thread.Sleep(effectiveShiftDelay);
                        if (SendKey(vk, scan, 0, out win32Err) == 0) return 6;
                        Thread.Sleep(effectiveHold);
                        if (SendKey(vk, scan, KEYEVENTF_KEYUP, out win32Err) == 0) return 6;
                        Thread.Sleep(effectiveShiftDelay);
                        if (SendKey(VK_LSHIFT, shiftScan, KEYEVENTF_KEYUP, out win32Err) == 0) return 6;
                        if (keyDelayMs > 0) Thread.Sleep(keyDelayMs);
                    }
                    else
                    {
                        if (SendKey(vk, scan, 0, out win32Err) == 0) return 6;
                        if (holdMs > 0) Thread.Sleep(holdMs);
                        if (SendKey(vk, scan, KEYEVENTF_KEYUP, out win32Err) == 0) return 6;
                        if (keyDelayMs > 0) Thread.Sleep(keyDelayMs);
                    }

                    typedChars++;
                    if (onProgress != null && (typedChars % 10 == 0 || typedChars == text.Length))
                    {
                        onProgress(typedChars, text.Length, currentLine, totalLines);
                    }
                }

                if (onProgress != null) onProgress(typedChars, text.Length, currentLine, totalLines);
                return 0;
            }
            finally
            {
                ReleaseShift(hkl);
                timeEndPeriod(1);
            }
        }
    }

    public class MainForm : Form
    {
        private TextBox _editor;
        private Button _btnPaste;
        private Button _btnClear;
        private Button _btnOpen;
        private Button _btnSave;
        private Button _btnStripComments;

        private ComboBox _cmbPreset;
        private NumericUpDown _numCountdown;
        private NumericUpDown _numKeyDelay;
        private NumericUpDown _numHold;
        private NumericUpDown _numShiftDelay;
        private NumericUpDown _numEnterDelay;

        private CheckBox _chkTrailingEnter;
        private CheckBox _chkSkipNonAscii;
        private CheckBox _chkAbortOnFocus;
        private CheckBox _chkTopMost;

        private Label _lblStats;
        private Label _lblCaps;
        private ProgressBar _progress;
        private Label _lblStatus;
        private Button _btnStart;
        private Button _btnStop;

        private System.Windows.Forms.Timer _capsTimer;
        private volatile bool _isRunning = false;
        private volatile bool _cancelRequested = false;
        private bool _updatingPreset = false;

        private static string DraftFilePath
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AutoTyper");
                return Path.Combine(dir, "draft.txt");
            }
        }

        public MainForm(string initialFile)
        {
            Text = "自动打字 v1.1 (AutoTyper)";
            Size = new Size(920, 690);
            MinimumSize = new Size(760, 540);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            TopMost = true;

            try
            {
                Icon exeIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (exeIcon != null) Icon = exeIcon;
            }
            catch { }

            BuildUi();
            LoadInitialContent(initialFile);
            UpdateStats();
            UpdateCapsIndicator();

            _capsTimer = new System.Windows.Forms.Timer();
            _capsTimer.Interval = 500;
            _capsTimer.Tick += delegate { UpdateCapsIndicator(); };
            _capsTimer.Start();

            FormClosing += MainForm_FormClosing;
        }

        private void BuildUi()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 5;
            root.Padding = new Padding(10);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            // Row 0: Toolbar
            FlowLayoutPanel toolbar = new FlowLayoutPanel();
            toolbar.Dock = DockStyle.Fill;
            toolbar.AutoSize = true;
            toolbar.WrapContents = true;
            toolbar.Margin = new Padding(0, 0, 0, 6);

            _btnPaste = MakeButton("粘贴剪贴板");
            _btnPaste.Click += BtnPaste_Click;
            _btnClear = MakeButton("清空");
            _btnClear.Click += delegate { _editor.Clear(); UpdateStats(); };
            _btnOpen = MakeButton("打开文件...");
            _btnOpen.Click += BtnOpen_Click;
            _btnSave = MakeButton("保存...");
            _btnSave.Click += BtnSave_Click;
            _btnStripComments = MakeButton("去除含汉字的注释行");
            _btnStripComments.Click += BtnStripComments_Click;

            toolbar.Controls.Add(_btnPaste);
            toolbar.Controls.Add(_btnClear);
            toolbar.Controls.Add(_btnOpen);
            toolbar.Controls.Add(_btnSave);
            toolbar.Controls.Add(_btnStripComments);
            root.Controls.Add(toolbar, 0, 0);

            // Row 1: Speed & Countdown
            FlowLayoutPanel speedBar = new FlowLayoutPanel();
            speedBar.Dock = DockStyle.Fill;
            speedBar.AutoSize = true;
            speedBar.WrapContents = true;
            speedBar.Margin = new Padding(0, 0, 0, 6);

            speedBar.Controls.Add(MakeInlineLabel("预设:"));
            _cmbPreset = new ComboBox();
            _cmbPreset.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbPreset.Width = 220;
            _cmbPreset.Items.AddRange(new object[] {
                "云桌面稳健-推荐 (6/4/6/35 ms)",
                "超稳慢速-多层远程 (12/6/10/55 ms)",
                "快速-低延迟 (3/2/4/20 ms)",
                "极速-仅限本机 (1/1/2/10 ms)",
                "自定义"
            });
            _cmbPreset.SelectedIndex = 0;
            _cmbPreset.SelectedIndexChanged += CmbPreset_SelectedIndexChanged;
            speedBar.Controls.Add(_cmbPreset);

            speedBar.Controls.Add(MakeInlineLabel("倒计时(s):"));
            _numCountdown = MakeNumeric(1, 30, 5, 52);
            speedBar.Controls.Add(_numCountdown);

            speedBar.Controls.Add(MakeInlineLabel("字间隔:"));
            _numKeyDelay = MakeNumeric(0, 100, 6, 54);
            _numKeyDelay.ValueChanged += OnCustomDelayChanged;
            speedBar.Controls.Add(_numKeyDelay);

            speedBar.Controls.Add(MakeInlineLabel("按下:"));
            _numHold = MakeNumeric(0, 30, 4, 50);
            _numHold.ValueChanged += OnCustomDelayChanged;
            speedBar.Controls.Add(_numHold);

            speedBar.Controls.Add(MakeInlineLabel("Shift:"));
            _numShiftDelay = MakeNumeric(2, 50, 6, 50);
            _numShiftDelay.ValueChanged += OnCustomDelayChanged;
            speedBar.Controls.Add(_numShiftDelay);

            speedBar.Controls.Add(MakeInlineLabel("换行:"));
            _numEnterDelay = MakeNumeric(0, 200, 35, 56);
            _numEnterDelay.ValueChanged += OnCustomDelayChanged;
            speedBar.Controls.Add(_numEnterDelay);

            root.Controls.Add(speedBar, 0, 1);

            // Row 2: Options
            FlowLayoutPanel optBar = new FlowLayoutPanel();
            optBar.Dock = DockStyle.Fill;
            optBar.AutoSize = true;
            optBar.WrapContents = true;
            optBar.Margin = new Padding(0, 0, 0, 6);

            _chkTrailingEnter = new CheckBox { Text = "末尾补回车(Linux命令直接执行)", AutoSize = true, Checked = false, Margin = new Padding(0, 3, 14, 3) };
            _chkSkipNonAscii = new CheckBox { Text = "跳过非ASCII字符", AutoSize = true, Checked = true, Margin = new Padding(0, 3, 14, 3) };
            _chkAbortOnFocus = new CheckBox { Text = "切窗口自动中止", AutoSize = true, Checked = true, Margin = new Padding(0, 3, 14, 3) };
            _chkTopMost = new CheckBox { Text = "窗口置顶", AutoSize = true, Checked = true, Margin = new Padding(0, 3, 6, 3) };
            _chkTopMost.CheckedChanged += delegate { TopMost = _chkTopMost.Checked; };

            optBar.Controls.Add(_chkTrailingEnter);
            optBar.Controls.Add(_chkSkipNonAscii);
            optBar.Controls.Add(_chkAbortOnFocus);
            optBar.Controls.Add(_chkTopMost);
            root.Controls.Add(optBar, 0, 2);

            // Row 3: Editor
            _editor = new TextBox();
            _editor.Dock = DockStyle.Fill;
            _editor.Multiline = true;
            _editor.ScrollBars = ScrollBars.Both;
            _editor.WordWrap = false;
            _editor.AcceptsReturn = true;
            _editor.AcceptsTab = true;
            _editor.MaxLength = 0;
            _editor.AllowDrop = true;
            _editor.Font = new Font("Consolas", 10f);
            _editor.TextChanged += delegate { UpdateStats(); };
            _editor.KeyDown += Editor_KeyDown;
            _editor.DragEnter += Editor_DragEnter;
            _editor.DragDrop += Editor_DragDrop;
            root.Controls.Add(_editor, 0, 3);

            // Row 4: Bottom Status & Action
            TableLayoutPanel bottom = new TableLayoutPanel();
            bottom.Dock = DockStyle.Fill;
            bottom.ColumnCount = 1;
            bottom.RowCount = 4;
            bottom.AutoSize = true;
            bottom.Margin = new Padding(0, 8, 0, 0);
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            bottom.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            TableLayoutPanel statsRow = new TableLayoutPanel();
            statsRow.Dock = DockStyle.Fill;
            statsRow.ColumnCount = 2;
            statsRow.AutoSize = true;
            statsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            statsRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _lblStats = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 10, 4) };
            _lblCaps = new Label { AutoSize = true, Anchor = AnchorStyles.Right, Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold), Margin = new Padding(10, 0, 0, 4) };
            statsRow.Controls.Add(_lblStats, 0, 0);
            statsRow.Controls.Add(_lblCaps, 1, 0);
            bottom.Controls.Add(statsRow, 0, 0);

            _progress = new ProgressBar();
            _progress.Dock = DockStyle.Fill;
            _progress.Height = 18;
            _progress.Minimum = 0;
            _progress.Maximum = 1000;
            _progress.Margin = new Padding(0, 2, 0, 6);
            bottom.Controls.Add(_progress, 0, 1);

            TableLayoutPanel actionRow = new TableLayoutPanel();
            actionRow.Dock = DockStyle.Fill;
            actionRow.ColumnCount = 3;
            actionRow.AutoSize = true;
            actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            _lblStatus = new Label
            {
                Text = "就绪：编辑、粘贴或拖入文件，然后点击右侧按钮开始倒计时。",
                AutoSize = true,
                MaximumSize = new Size(600, 0),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 10, 4)
            };

            _btnStart = new Button();
            _btnStart.Text = "开始倒计时并输入";
            _btnStart.AutoSize = true;
            _btnStart.Padding = new Padding(14, 6, 14, 6);
            _btnStart.BackColor = Color.FromArgb(22, 136, 72);
            _btnStart.ForeColor = Color.White;
            _btnStart.FlatStyle = FlatStyle.Flat;
            _btnStart.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            _btnStart.Click += BtnStart_Click;

            _btnStop = new Button();
            _btnStop.Text = "停止 (Esc)";
            _btnStop.AutoSize = true;
            _btnStop.Padding = new Padding(12, 6, 12, 6);
            _btnStop.BackColor = Color.FromArgb(196, 43, 28);
            _btnStop.ForeColor = Color.White;
            _btnStop.FlatStyle = FlatStyle.Flat;
            _btnStop.Enabled = false;
            _btnStop.Margin = new Padding(8, 0, 0, 0);
            _btnStop.Click += delegate { _cancelRequested = true; };

            actionRow.Controls.Add(_lblStatus, 0, 0);
            actionRow.Controls.Add(_btnStart, 1, 0);
            actionRow.Controls.Add(_btnStop, 2, 0);
            bottom.Controls.Add(actionRow, 0, 2);

            Label lblTip = new Label();
            lblTip.Text = "提示：强烈建议在本机和无影云内按 Win+空格 切换到纯【ENG 英文键盘】（不要停留在中文输入法的“英”模式，避免高频 Shift 触发中英文切换导致丢大小写和下划线）；按 Esc 或切窗口可随时中止。";
            lblTip.ForeColor = Color.DimGray;
            lblTip.AutoSize = true;
            lblTip.MaximumSize = new Size(870, 0);
            lblTip.Margin = new Padding(0, 6, 0, 0);
            bottom.Controls.Add(lblTip, 0, 3);

            root.Controls.Add(bottom, 0, 4);
        }

        private Button MakeButton(string text)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            b.Padding = new Padding(8, 3, 8, 3);
            b.Margin = new Padding(0, 0, 6, 0);
            return b;
        }

        private Label MakeInlineLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(4, 6, 2, 0)
            };
        }

        private NumericUpDown MakeNumeric(int min, int max, int val, int width)
        {
            return new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Value = val,
                Width = width,
                Margin = new Padding(0, 2, 6, 0)
            };
        }

        private void Editor_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.A)
            {
                _editor.SelectAll();
                e.SuppressKeyPress = true;
            }
        }

        private void Editor_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
            }
        }

        private void Editor_DragDrop(object sender, DragEventArgs e)
        {
            try
            {
                if (e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0 && File.Exists(files[0]))
                {
                    string content = File.ReadAllText(files[0], Encoding.UTF8);
                    _editor.Text = TextRules.ToEditorText(content);
                    UpdateStats();
                    _lblStatus.Text = "已拖入加载：" + Path.GetFileName(files[0]);
                }
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "读取拖入文件失败：" + ex.Message;
            }
        }

        private void CmbPreset_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_updatingPreset) return;
            _updatingPreset = true;
            try
            {
                switch (_cmbPreset.SelectedIndex)
                {
                    case 0: SetDelays(6, 4, 6, 35); break;
                    case 1: SetDelays(12, 6, 10, 55); break;
                    case 2: SetDelays(3, 2, 4, 20); break;
                    case 3: SetDelays(1, 1, 2, 10); break;
                }
            }
            finally
            {
                _updatingPreset = false;
            }
        }

        private void SetDelays(int keyDelay, int hold, int shiftDelay, int enterDelay)
        {
            _numKeyDelay.Value = keyDelay;
            _numHold.Value = hold;
            _numShiftDelay.Value = shiftDelay;
            _numEnterDelay.Value = enterDelay;
        }

        private void OnCustomDelayChanged(object sender, EventArgs e)
        {
            if (_updatingPreset) return;
            _updatingPreset = true;
            try
            {
                _cmbPreset.SelectedIndex = 4;
            }
            finally
            {
                _updatingPreset = false;
            }
        }

        private void LoadInitialContent(string initialFile)
        {
            try
            {
                if (!string.IsNullOrEmpty(initialFile) && File.Exists(initialFile))
                {
                    string content = File.ReadAllText(initialFile, Encoding.UTF8);
                    _editor.Text = TextRules.ToEditorText(content);
                    _lblStatus.Text = "已加载文件：" + Path.GetFileName(initialFile);
                    return;
                }

                string draft = DraftFilePath;
                if (File.Exists(draft))
                {
                    string content = File.ReadAllText(draft, Encoding.UTF8);
                    _editor.Text = TextRules.ToEditorText(content);
                    _lblStatus.Text = "已恢复上次未清空的草稿。";
                }
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "读取初始内容失败：" + ex.Message;
            }
        }

        private void BtnPaste_Click(object sender, EventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    string clip = Clipboard.GetText();
                    _editor.Text = TextRules.ToEditorText(clip);
                    UpdateStats();
                    _lblStatus.Text = "已从剪贴板粘贴文本。";
                }
                else
                {
                    _lblStatus.Text = "剪贴板中没有文本内容。";
                }
            }
            catch (Exception ex)
            {
                _lblStatus.Text = "读取剪贴板失败：" + ex.Message;
            }
        }

        private void BtnOpen_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Filter = "All Files (*.*)|*.*|Text / Script (*.txt;*.sh;*.sp;*.py)|*.txt;*.sh;*.sp;*.py";
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    string content = File.ReadAllText(dlg.FileName, Encoding.UTF8);
                    _editor.Text = TextRules.ToEditorText(content);
                    UpdateStats();
                    _lblStatus.Text = "已打开：" + dlg.FileName;
                }
            }
        }

        private void BtnSave_Click(object sender, EventArgs e)
        {
            using (SaveFileDialog dlg = new SaveFileDialog())
            {
                dlg.Filter = "Text (*.txt)|*.txt|Script (*.sh;*.sp)|*.sh;*.sp|All Files (*.*)|*.*";
                dlg.FileName = "input.txt";
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    string normalized = TextRules.NormalizeNewlines(_editor.Text);
                    File.WriteAllText(dlg.FileName, normalized, new UTF8Encoding(false));
                    _lblStatus.Text = "已保存到：" + dlg.FileName;
                }
            }
        }

        private void BtnStripComments_Click(object sender, EventArgs e)
        {
            string normalized = TextRules.NormalizeNewlines(_editor.Text);
            string[] lines = normalized.Split('\n');
            List<string> kept = new List<string>();
            int removed = 0;

            foreach (string line in lines)
            {
                if (TextRules.IsHanComment(line))
                {
                    removed++;
                    continue;
                }
                kept.Add(line);
            }

            if (removed > 0)
            {
                _editor.Text = string.Join(Environment.NewLine, kept.ToArray());
                UpdateStats();
            }
            _lblStatus.Text = removed > 0
                ? string.Format("已移除 {0} 行含汉字的 # 注释。", removed)
                : "未发现含汉字的 # 注释行。";
        }

        private void UpdateStats()
        {
            string normalized = TextRules.NormalizeNewlines(_editor.Text);
            int lineCount = string.IsNullOrEmpty(normalized) ? 0 : normalized.Split('\n').Length;
            int nonAscii = 0;
            for (int i = 0; i < normalized.Length; i++)
            {
                if (normalized[i] > 127) nonAscii++;
            }

            _lblStats.Text = string.Format("字符: {0}   行数: {1}   非ASCII字符: {2}",
                normalized.Length, lineCount, nonAscii);
            _lblStats.ForeColor = nonAscii > 0 ? Color.DarkOrange : SystemColors.ControlText;
        }

        private void UpdateCapsIndicator()
        {
            bool capsOn = NativeTyper.IsCapsLockOn();
            _lblCaps.Text = capsOn ? "Caps Lock: 开启 (请关闭!)" : "Caps Lock: 关闭";
            _lblCaps.ForeColor = capsOn ? Color.Red : Color.ForestGreen;
        }

        private void SetRunningState(bool running)
        {
            _isRunning = running;
            _btnStart.Enabled = !running;
            _btnStop.Enabled = running;
            _editor.ReadOnly = running;
            _btnPaste.Enabled = !running;
            _btnClear.Enabled = !running;
            _btnOpen.Enabled = !running;
            _btnStripComments.Enabled = !running;
            _cmbPreset.Enabled = !running;
            _numCountdown.Enabled = !running;
            _numKeyDelay.Enabled = !running;
            _numHold.Enabled = !running;
            _numShiftDelay.Enabled = !running;
            _numEnterDelay.Enabled = !running;
        }

        private void SafeInvoke(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(action);
            }
            catch { }
        }

        private void BtnStart_Click(object sender, EventArgs e)
        {
            if (_isRunning) return;

            string raw = TextRules.NormalizeNewlines(_editor.Text);
            if (string.IsNullOrEmpty(raw))
            {
                _lblStatus.Text = "文本框为空，请先输入或粘贴内容。";
                return;
            }

            if (_chkTrailingEnter.Checked && !raw.EndsWith("\n"))
            {
                raw += "\n";
            }

            int countdown = (int)_numCountdown.Value;
            int keyDelay = (int)_numKeyDelay.Value;
            int hold = (int)_numHold.Value;
            int shiftDelay = (int)_numShiftDelay.Value;
            int enterDelay = (int)_numEnterDelay.Value;
            bool skipNonAscii = _chkSkipNonAscii.Checked;
            bool abortOnFocus = _chkAbortOnFocus.Checked;

            _cancelRequested = false;
            _progress.Value = 0;
            SetRunningState(true);

            int selfPid = Process.GetCurrentProcess().Id;

            Thread worker = new Thread(delegate()
            {
                try
                {
                    for (int sec = countdown; sec >= 1; sec--)
                    {
                        int s = sec;
                        SafeInvoke(delegate {
                            _lblStatus.ForeColor = Color.RoyalBlue;
                            _lblStatus.Text = string.Format("倒计时 {0} 秒... 请立即点击目标窗口中的输入光标位置！", s);
                        });
                        try { Console.Beep(800, 90); } catch { }

                        for (int step = 0; step < 10; step++)
                        {
                            if (_cancelRequested || NativeTyper.IsEscapeDown())
                            {
                                SafeInvoke(delegate {
                                    _lblStatus.ForeColor = Color.DarkOrange;
                                    _lblStatus.Text = "已在倒计时阶段取消。";
                                    SetRunningState(false);
                                });
                                return;
                            }
                            Thread.Sleep(100);
                        }
                    }

                    IntPtr targetHwnd = NativeTyper.GetForegroundWindow();
                    if (targetHwnd == IntPtr.Zero)
                    {
                        SafeInvoke(delegate {
                            _lblStatus.ForeColor = Color.Red;
                            _lblStatus.Text = "错误：未检测到活动窗口。";
                            SetRunningState(false);
                        });
                        return;
                    }

                    uint targetPid;
                    NativeTyper.GetWindowThreadProcessId(targetHwnd, out targetPid);
                    string procName = NativeTyper.GetProcessName(targetPid);
                    string winTitle = NativeTyper.GetWindowTitle(targetHwnd);

                    if ((int)targetPid == selfPid || procName.Equals("Antigravity", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(delegate {
                            _lblStatus.ForeColor = Color.Red;
                            _lblStatus.Text = string.Format("已中止：当前前台仍是 {0}，请在倒计时内点击目标窗口。", procName);
                            SetRunningState(false);
                        });
                        return;
                    }

                    string elevDetail;
                    bool targetElev = NativeTyper.IsPidElevatedOrProtected(targetPid, out elevDetail);
                    bool selfAdmin = NativeTyper.IsCurrentProcessAdmin();
                    string prefixWarn = (!selfAdmin && targetElev)
                        ? "[警告:目标为管理员权限，可能被UIPI拦截] "
                        : "";

                    SafeInvoke(delegate {
                        _lblStatus.ForeColor = Color.RoyalBlue;
                        _lblStatus.Text = string.Format("{0}正在向 {1} ({2}) 输入...", prefixWarn, procName, winTitle);
                    });

                    IntPtr hkl = NativeTyper.GetUsKeyboardLayout();
                    int typedChars, currentLine, skippedCount, win32Err;
                    Stopwatch sw = Stopwatch.StartNew();

                    int status = NativeTyper.TypeText(
                        raw,
                        targetHwnd,
                        hkl,
                        keyDelay,
                        hold,
                        shiftDelay,
                        enterDelay,
                        abortOnFocus,
                        skipNonAscii,
                        delegate { return _cancelRequested; },
                        delegate(int done, int total, int line, int lines)
                        {
                            SafeInvoke(delegate {
                                int pct = total > 0 ? (int)Math.Min(1000, (long)done * 1000 / total) : 1000;
                                _progress.Value = pct;
                                _lblStatus.Text = string.Format("{0}正在输入 {1}：第 {2}/{3} 行（{4}/{5} 字符）",
                                    prefixWarn, procName, line, lines, done, total);
                            });
                        },
                        out typedChars,
                        out currentLine,
                        out skippedCount,
                        out win32Err);

                    sw.Stop();
                    double secTotal = Math.Max(sw.Elapsed.TotalSeconds, 0.001);
                    double cps = typedChars / secTotal;

                    SafeInvoke(delegate {
                        if (status == 0)
                        {
                            _progress.Value = 1000;
                            _lblStatus.ForeColor = Color.ForestGreen;
                            _lblStatus.Text = string.Format("完成：共输入 {0} 字符（跳过 {1} 个非ASCII/未知），耗时 {2:N2}s（{3:N0} 字符/秒）。",
                                typedChars - skippedCount, skippedCount, secTotal, cps);
                        }
                        else if (status == 4)
                        {
                            _lblStatus.ForeColor = Color.DarkOrange;
                            _lblStatus.Text = string.Format("已停止（按下 Esc 或点击停止）：已输入 {0}/{1} 字符（第 {2} 行）。",
                                typedChars, raw.Length, currentLine);
                        }
                        else if (status == 5)
                        {
                            _lblStatus.ForeColor = Color.DarkOrange;
                            _lblStatus.Text = string.Format("已中止（窗口焦点离开目标窗口）：已输入 {0}/{1} 字符（第 {2} 行）。",
                                typedChars, raw.Length, currentLine);
                        }
                        else
                        {
                            _lblStatus.ForeColor = Color.Red;
                            _lblStatus.Text = string.Format("错误：SendInput 失败（Win32Error={0}），已输入 {1} 字符。请尝试以管理员身份运行。",
                                win32Err, typedChars);
                        }
                        SetRunningState(false);
                    });
                }
                catch (Exception ex)
                {
                    SafeInvoke(delegate {
                        _lblStatus.ForeColor = Color.Red;
                        _lblStatus.Text = "发生异常：" + ex.Message;
                        SetRunningState(false);
                    });
                }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            _cancelRequested = true;
            if (_capsTimer != null) _capsTimer.Stop();

            try
            {
                string draft = DraftFilePath;
                string dir = Path.GetDirectoryName(draft);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(draft, TextRules.NormalizeNewlines(_editor.Text), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            try { NativeTyper.SetProcessDPIAware(); } catch { }
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string initialFile = (args != null && args.Length > 0) ? args[0] : "";
                Application.Run(new MainForm(initialFile));
            }
            catch (Exception ex)
            {
                MessageBox.Show("启动失败：\n" + ex.ToString(), "自动打字", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
