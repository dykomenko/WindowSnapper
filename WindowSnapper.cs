using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Drawing;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace WindowSnapper
{
    class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new WindowSnapperApp());
        }
    }

    public class Settings
    {
        public bool ShowTrayIcon { get; set; } = true;
        public bool AutoStart { get; set; } = false;
        public int WindowGap { get; set; } = 5;

        private static string SettingsPath => Path.Combine(
            Path.GetDirectoryName(Application.ExecutablePath),
            "settings.json");

        public static Settings Load()
        {
            try
            {
                if (File.Exists(SettingsPath))
                {
                    string json = File.ReadAllText(SettingsPath);
                    return JsonSerializer.Deserialize<Settings>(json) ?? new Settings();
                }
            }
            catch { }
            return new Settings();
        }

        public void Save()
        {
            try
            {
                string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(SettingsPath, json);
            }
            catch { }
        }
    }

    public class WindowSnapperApp : ApplicationContext
    {
        private NotifyIcon trayIcon;
        private MouseHook mouseHook;
        private KeyboardHook keyboardHook;
        private bool isShiftPressed = false;
        private bool isCtrlPressed = false;
        private IntPtr lastDraggedWindow = IntPtr.Zero;
        private Point lastMousePos;
        private Settings settings;

        // Для отката окон в предыдущее состояние
        private Dictionary<IntPtr, RECT> previousWindowStates = new Dictionary<IntPtr, RECT>();

        private ToolStripMenuItem showIconMenuItem;
        private ToolStripMenuItem autoStartMenuItem;

        public WindowSnapperApp()
        {
            settings = Settings.Load();

            // Создаём простую иконку программно
            Icon appIcon = CreateSimpleIcon();

            // Создаём контекстное меню
            var contextMenu = new ContextMenuStrip();

            showIconMenuItem = new ToolStripMenuItem("Показывать иконку", null, ToggleShowIcon);
            showIconMenuItem.Checked = settings.ShowTrayIcon;

            autoStartMenuItem = new ToolStripMenuItem("Автозапуск", null, ToggleAutoStart);
            autoStartMenuItem.Checked = settings.AutoStart;

            contextMenu.Items.Add(showIconMenuItem);
            contextMenu.Items.Add(autoStartMenuItem);
            contextMenu.Items.Add(new ToolStripSeparator());
            contextMenu.Items.Add("Выход", null, (s, e) => Application.Exit());

            // Создаём иконку в трее
            trayIcon = new NotifyIcon()
            {
                Icon = appIcon,
                ContextMenuStrip = contextMenu,
                Visible = settings.ShowTrayIcon,
                Text = "Window Snapper\nShift+клик - расширить\nCtrl+клик - откатить"
            };

            // Устанавливаем хуки
            mouseHook = new MouseHook();
            mouseHook.MouseAction += OnMouseAction;
            mouseHook.Start();

            keyboardHook = new KeyboardHook();
            keyboardHook.KeyDown += (k) => {
                if (k == Keys.ShiftKey || k == Keys.LShiftKey || k == Keys.RShiftKey) isShiftPressed = true;
                if (k == Keys.ControlKey || k == Keys.LControlKey || k == Keys.RControlKey) isCtrlPressed = true;
            };
            keyboardHook.KeyUp += (k) => {
                if (k == Keys.ShiftKey || k == Keys.LShiftKey || k == Keys.RShiftKey) isShiftPressed = false;
                if (k == Keys.ControlKey || k == Keys.LControlKey || k == Keys.RControlKey) isCtrlPressed = false;
            };
            keyboardHook.Start();

            // Применяем автозапуск
            UpdateAutoStart();
        }

        private Icon CreateSimpleIcon()
        {
            // Создаём простую серую иконку 16x16 с квадратом
            Bitmap bmp = new Bitmap(16, 16);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                // Рисуем простой квадрат со стрелками наружу
                using (Pen pen = new Pen(Color.Gray, 1))
                {
                    g.DrawRectangle(pen, 3, 3, 9, 9);
                    // Стрелки по углам
                    g.DrawLine(pen, 1, 1, 3, 3);
                    g.DrawLine(pen, 14, 1, 12, 3);
                    g.DrawLine(pen, 1, 14, 3, 12);
                    g.DrawLine(pen, 14, 14, 12, 12);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        private void ToggleShowIcon(object sender, EventArgs e)
        {
            settings.ShowTrayIcon = !settings.ShowTrayIcon;
            showIconMenuItem.Checked = settings.ShowTrayIcon;
            settings.Save();

            if (!settings.ShowTrayIcon)
            {
                // Предупреждаем пользователя
                MessageBox.Show(
                    "Иконка будет скрыта. Для выхода из программы используйте Диспетчер задач.\n\n" +
                    "Чтобы снова показать иконку, измените ShowTrayIcon на true в файле settings.json рядом с программой.",
                    "Window Snapper",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                trayIcon.Visible = false;
            }
            else
            {
                trayIcon.Visible = true;
            }
        }

        private void ToggleAutoStart(object sender, EventArgs e)
        {
            settings.AutoStart = !settings.AutoStart;
            autoStartMenuItem.Checked = settings.AutoStart;
            settings.Save();
            UpdateAutoStart();
        }

        private void UpdateAutoStart()
        {
            const string keyName = "WindowSnapper";
            string exePath = Application.ExecutablePath;

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (settings.AutoStart)
                    {
                        key?.SetValue(keyName, $"\"{exePath}\"");
                    }
                    else
                    {
                        key?.DeleteValue(keyName, false);
                    }
                }
            }
            catch { }
        }

        private void OnMouseAction(MouseMessages msg, Point pt, IntPtr hwnd)
        {
            if (msg == MouseMessages.WM_LBUTTONDOWN)
            {
                lastMousePos = pt;

                if (isShiftPressed || isCtrlPressed)
                {
                    IntPtr window = NativeMethods.WindowFromPoint(pt);
                    if (window != IntPtr.Zero)
                    {
                        IntPtr topWindow = GetTopLevelWindow(window);
                        if (IsWindowTitleBar(topWindow, pt))
                        {
                            lastDraggedWindow = topWindow;
                        }
                    }
                }
            }
            else if (msg == MouseMessages.WM_LBUTTONUP)
            {
                if (lastDraggedWindow != IntPtr.Zero)
                {
                    if (IsWindowTitleBar(lastDraggedWindow, lastMousePos))
                    {
                        if (isCtrlPressed)
                        {
                            // Ctrl+клик - откатить окно
                            RestoreWindow(lastDraggedWindow);
                        }
                        else if (isShiftPressed)
                        {
                            // Shift+клик - расширить окно
                            ExpandWindow(lastDraggedWindow);
                        }
                    }
                }
                lastDraggedWindow = IntPtr.Zero;
            }
        }

        private void RestoreWindow(IntPtr hwnd)
        {
            if (previousWindowStates.TryGetValue(hwnd, out RECT prevRect))
            {
                // Откатываем к предыдущему состоянию
                NativeMethods.SetWindowPos(hwnd, IntPtr.Zero,
                    prevRect.Left, prevRect.Top,
                    prevRect.Right - prevRect.Left, prevRect.Bottom - prevRect.Top,
                    SetWindowPosFlags.SWP_NOZORDER | SetWindowPosFlags.SWP_NOACTIVATE);
                previousWindowStates.Remove(hwnd);
            }
            else
            {
                // Нет сохранённого состояния - восстанавливаем стандартный размер по центру экрана
                Screen screen = Screen.FromHandle(hwnd);
                Rectangle workArea = screen.WorkingArea;

                int defaultWidth = Math.Min(800, workArea.Width * 2 / 3);
                int defaultHeight = Math.Min(600, workArea.Height * 2 / 3);
                int x = workArea.Left + (workArea.Width - defaultWidth) / 2;
                int y = workArea.Top + (workArea.Height - defaultHeight) / 2;

                NativeMethods.SetWindowPos(hwnd, IntPtr.Zero,
                    x, y, defaultWidth, defaultHeight,
                    SetWindowPosFlags.SWP_NOZORDER | SetWindowPosFlags.SWP_NOACTIVATE);
            }
        }

        private void ExpandWindow(IntPtr hwnd)
        {
            RECT rect;
            if (!NativeMethods.GetWindowRect(hwnd, out rect)) return;

            // Сохраняем текущее состояние для отката
            previousWindowStates[hwnd] = rect;

            Screen screen = Screen.FromHandle(hwnd);
            Rectangle workArea = screen.WorkingArea;

            List<RECT> otherWindows = GetOtherVisibleWindows(hwnd);

            int newLeft = rect.Left;
            int newRight = rect.Right;
            int newTop = rect.Top;
            int newBottom = rect.Bottom;

            for (int iteration = 0; iteration < 10; iteration++)
            {
                int prevLeft = newLeft;
                int prevRight = newRight;
                int prevTop = newTop;
                int prevBottom = newBottom;

                newLeft = FindNearestObstacleLeft(rect.Left, newTop, newBottom, workArea, otherWindows);
                newRight = FindNearestObstacleRight(rect.Right, newTop, newBottom, workArea, otherWindows);
                newTop = FindNearestObstacleTop(rect.Top, newLeft, newRight, workArea, otherWindows);
                newBottom = FindNearestObstacleBottom(rect.Bottom, newLeft, newRight, workArea, otherWindows);

                if (newLeft == prevLeft && newRight == prevRight &&
                    newTop == prevTop && newBottom == prevBottom)
                {
                    break;
                }
            }

            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero,
                newLeft, newTop,
                newRight - newLeft, newBottom - newTop,
                SetWindowPosFlags.SWP_NOZORDER | SetWindowPosFlags.SWP_NOACTIVATE);
        }

        private int FindNearestObstacleLeft(int currentLeft, int top, int bottom, Rectangle workArea, List<RECT> windows)
        {
            int nearest = workArea.Left;
            int gap = settings.WindowGap;

            foreach (var win in windows)
            {
                // Проверяем окна слева от текущей позиции
                if (win.Right <= currentLeft && win.Right + gap > nearest)
                {
                    // Проверяем вертикальное пересечение
                    if (!(win.Bottom <= top || win.Top >= bottom))
                    {
                        nearest = win.Right + gap; // Добавляем зазор
                    }
                }
            }

            return nearest;
        }

        private int FindNearestObstacleRight(int currentRight, int top, int bottom, Rectangle workArea, List<RECT> windows)
        {
            int nearest = workArea.Right;
            int gap = settings.WindowGap;

            foreach (var win in windows)
            {
                if (win.Left >= currentRight && win.Left - gap < nearest)
                {
                    if (!(win.Bottom <= top || win.Top >= bottom))
                    {
                        nearest = win.Left - gap; // Добавляем зазор
                    }
                }
            }

            return nearest;
        }

        private int FindNearestObstacleTop(int currentTop, int left, int right, Rectangle workArea, List<RECT> windows)
        {
            int nearest = workArea.Top;
            int gap = settings.WindowGap;

            foreach (var win in windows)
            {
                if (win.Bottom <= currentTop && win.Bottom + gap > nearest)
                {
                    if (!(win.Right <= left || win.Left >= right))
                    {
                        nearest = win.Bottom + gap; // Добавляем зазор
                    }
                }
            }

            return nearest;
        }

        private int FindNearestObstacleBottom(int currentBottom, int left, int right, Rectangle workArea, List<RECT> windows)
        {
            int nearest = workArea.Bottom;
            int gap = settings.WindowGap;

            foreach (var win in windows)
            {
                if (win.Top >= currentBottom && win.Top - gap < nearest)
                {
                    if (!(win.Right <= left || win.Left >= right))
                    {
                        nearest = win.Top - gap; // Добавляем зазор
                    }
                }
            }

            return nearest;
        }

        private List<RECT> GetOtherVisibleWindows(IntPtr excludeHwnd)
        {
            List<RECT> windows = new List<RECT>();

            NativeMethods.EnumWindows((hwnd, lParam) =>
            {
                if (hwnd != excludeHwnd &&
                    NativeMethods.IsWindowVisible(hwnd) &&
                    !NativeMethods.IsIconic(hwnd))
                {
                    RECT rect;
                    if (NativeMethods.GetWindowRect(hwnd, out rect))
                    {
                        // Игнорируем очень маленькие окна
                        if (rect.Right - rect.Left > 50 && rect.Bottom - rect.Top > 50)
                        {
                            windows.Add(rect);
                        }
                    }
                }
                return true;
            }, IntPtr.Zero);

            return windows;
        }

        private IntPtr GetTopLevelWindow(IntPtr hwnd)
        {
            IntPtr parent = hwnd;
            IntPtr last = hwnd;

            while (parent != IntPtr.Zero)
            {
                last = parent;
                parent = NativeMethods.GetParent(parent);
            }

            return last;
        }

        private bool IsWindowTitleBar(IntPtr hwnd, Point pt)
        {
            RECT rect;
            if (!NativeMethods.GetWindowRect(hwnd, out rect)) return false;

            return pt.Y >= rect.Top && pt.Y <= rect.Top + 40;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                mouseHook?.Stop();
                keyboardHook?.Stop();
                trayIcon?.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    public enum MouseMessages
    {
        WM_LBUTTONDOWN = 0x0201,
        WM_LBUTTONUP = 0x0202,
        WM_MOUSEMOVE = 0x0200,
        WM_LBUTTONDBLCLK = 0x0203,
        WM_RBUTTONDOWN = 0x0204,
        WM_RBUTTONUP = 0x0205
    }

    public class MouseHook
    {
        private const int WH_MOUSE_LL = 14;
        private NativeMethods.HookProc hookProc;
        private IntPtr hookId = IntPtr.Zero;

        public event Action<MouseMessages, Point, IntPtr> MouseAction;

        public void Start()
        {
            hookProc = HookCallback;
            hookId = SetHook(hookProc);
        }

        public void Stop()
        {
            if (hookId != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(hookId);
                hookId = IntPtr.Zero;
            }
        }

        private IntPtr SetHook(NativeMethods.HookProc proc)
        {
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                return NativeMethods.SetWindowsHookEx(WH_MOUSE_LL, proc,
                    NativeMethods.GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                MSLLHOOKSTRUCT hookStruct = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                MouseMessages msg = (MouseMessages)wParam;

                IntPtr hwnd = NativeMethods.WindowFromPoint(hookStruct.pt);
                MouseAction?.Invoke(msg, hookStruct.pt, hwnd);
            }
            return NativeMethods.CallNextHookEx(hookId, nCode, wParam, lParam);
        }
    }

    public class KeyboardHook
    {
        private const int WH_KEYBOARD_LL = 13;
        private NativeMethods.HookProc hookProc;
        private IntPtr hookId = IntPtr.Zero;

        public event Action<Keys> KeyDown;
        public event Action<Keys> KeyUp;

        public void Start()
        {
            hookProc = HookCallback;
            hookId = SetHook(hookProc);
        }

        public void Stop()
        {
            if (hookId != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(hookId);
                hookId = IntPtr.Zero;
            }
        }

        private IntPtr SetHook(NativeMethods.HookProc proc)
        {
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                return NativeMethods.SetWindowsHookEx(WH_KEYBOARD_LL, proc,
                    NativeMethods.GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int vkCode = Marshal.ReadInt32(lParam);
                Keys key = (Keys)vkCode;

                if (wParam == (IntPtr)0x0100 || wParam == (IntPtr)0x0104)
                    KeyDown?.Invoke(key);
                else if (wParam == (IntPtr)0x0101 || wParam == (IntPtr)0x0105)
                    KeyUp?.Invoke(key);
            }
            return NativeMethods.CallNextHookEx(hookId, nCode, wParam, lParam);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public Point pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [Flags]
    public enum SetWindowPosFlags : uint
    {
        SWP_NOSIZE = 0x0001,
        SWP_NOMOVE = 0x0002,
        SWP_NOZORDER = 0x0004,
        SWP_NOACTIVATE = 0x0010,
    }

    public static class NativeMethods
    {
        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(Point pt);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, SetWindowPosFlags uFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    }
}
