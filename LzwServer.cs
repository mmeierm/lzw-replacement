using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

internal static class LzwServer
{
    private const uint SetValue = 0x46f, ResetString = 0x471, SourceString = 0x472,
        TargetString = 0x473, EndString = 0x474, Start = 0x658, Stop = 0x659,
        Pause = 0x65a, Resume = 0x65b, ClientWindow = 0x65c,
        NeedVolume = 0x65d, Finished = 0x65e;
    private static readonly uint[] fields = new uint[31];
    private static readonly byte[] source = new byte[260], target = new byte[260];
    private static int stringPosition;
    private static IntPtr client, window;
    private static uint aliveMessage;
    private static bool busy, continuation, cancelled, paused;
    private static string currentSource = "";
    private static long totalRead, totalWritten;
    private static readonly WindowProc callback = WindowProcedure;
    private static readonly Encoding ansi = Encoding.Default;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct WindowClass
    {
        internal uint style;
        internal WindowProc proc;
        internal int classExtra, windowExtra;
        internal IntPtr instance, icon, cursor, background;
        [MarshalAs(UnmanagedType.LPStr)] internal string menuName;
        [MarshalAs(UnmanagedType.LPStr)] internal string className;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { internal int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        internal IntPtr hwnd;
        internal uint message;
        internal IntPtr wParam, lParam;
        internal uint time;
        internal Point point;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern ushort RegisterClass(ref WindowClass value);
    [DllImport("user32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title,
        uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu,
        IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    private static extern int GetMessage(out Message message, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")]
    private static extern bool PeekMessage(out Message message, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr DispatchMessage(ref Message message);
    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            long id;
            if (args.Length == 0 || !long.TryParse(args[0], NumberStyles.Integer,
                CultureInfo.InvariantCulture, out id))
                throw new ArgumentException("Expected the InstallShield server identifier.");
            IntPtr instance = GetModuleHandle(null);
            WindowClass wc = new WindowClass();
            wc.proc = callback;
            wc.instance = instance;
            wc.className = "LZWServer";
            if (RegisterClass(ref wc) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            window = CreateWindowEx(0, wc.className, wc.className + "-" +
                id.ToString(CultureInfo.InvariantCulture), 0x80000000, 0, 0, 0, 0,
                IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (window == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            aliveMessage = RegisterWindowMessage("LZW_IS_CLIENT_ALIVE_SE");
            uint ack = RegisterWindowMessage("LZW_SERVER_ACK_SE");
            if (aliveMessage == 0 || ack == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!PostMessage(new IntPtr(0xffff), ack, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            Message msg;
            int result;
            while ((result = GetMessage(out msg, IntPtr.Zero, 0, 0)) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            if (result < 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            return 0;
        }
        catch (Exception ex)
        {
            Log(ex);
            return 1;
        }
    }

    private static IntPtr WindowProcedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            uint w = unchecked((uint)wParam.ToInt32());
            uint l = unchecked((uint)lParam.ToInt32());
            if (message == aliveMessage && aliveMessage != 0)
            {
                if (!IsWindow(client)) { cancelled = true; PostQuitMessage(0); }
            }
            else if (message == SetValue)
            {
                if (w >= 1 && w <= 30) fields[w] = l;
            }
            else if (message == ResetString) stringPosition = 0;
            else if (message == SourceString || message == TargetString)
            {
                byte[] destination = message == SourceString ? source : target;
                if (w > 4 || stringPosition + w > destination.Length)
                    throw new InvalidDataException("Invalid filename message.");
                for (int i = 0; i < w; i++) destination[stringPosition++] = (byte)(l >> (8 * i));
            }
            else if (message == EndString)
            {
                byte[] destination = w == SourceString ? source : w == TargetString ? target : null;
                if (destination == null || l >= destination.Length)
                    throw new InvalidDataException("Invalid filename terminator.");
                destination[l] = 0;
                stringPosition = 0;
            }
            else if (message == ClientWindow) client = lParam;
            else if (message == Stop || message == 2)
            {
                cancelled = true;
                if (!busy) PostQuitMessage(0);
            }
            else if (message == Pause) paused = true;
            else if (message == Resume) paused = false;
            else if (message == Start)
            {
                if (busy) continuation = true;
                else ProcessRequest();
            }
            else return DefWindowProc(hwnd, message, wParam, lParam);
        }
        catch (Exception ex)
        {
            Log(ex);
            if (busy) cancelled = true;
            else
            {
                if (IsWindow(client))
                {
                    SendMessage(client, SetValue, new IntPtr(8), new IntPtr(0x10));
                    SendMessage(client, SetValue, new IntPtr(21), new IntPtr(-37));
                    if (!PostMessage(client, Finished, IntPtr.Zero, IntPtr.Zero))
                        Log(new Win32Exception(Marshal.GetLastWin32Error()));
                }
                PostQuitMessage(1);
            }
        }
        return IntPtr.Zero;
    }

    private static string ReadName(byte[] bytes)
    {
        int length = Array.IndexOf(bytes, (byte)0);
        if (length < 0) throw new InvalidDataException("Unterminated filename.");
        return ansi.GetString(bytes, 0, length);
    }

    private static void Pump()
    {
        Message msg;
        while (PeekMessage(out msg, IntPtr.Zero, 0, 0, 1))
        {
            if (msg.message == 0x12) { cancelled = true; break; }
            TranslateMessage(ref msg);
            DispatchMessage(ref msg);
        }
        if (cancelled || (client != IntPtr.Zero && !IsWindow(client)))
            throw new OperationCanceledException("Setup cancelled or exited.");
    }

    private static void WaitForVolume()
    {
        fields[8] |= 4;
        SendFields();
        if (!PostMessage(client, NeedVolume, IntPtr.Zero, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        continuation = false;
        Stopwatch timer = Stopwatch.StartNew();
        while (!continuation)
        {
            Pump();
            if (timer.ElapsedMilliseconds > 300000)
                throw new IOException("Timed out waiting for the next archive volume.");
            Thread.Sleep(10);
        }
        fields[8] &= ~4U;
        fields[8] |= 2;
    }

    private static void ProcessRequest()
    {
        busy = true;
        cancelled = false;
        totalRead = totalWritten = 0;
        fields[8] = (fields[8] ^ 1U) | 2U;
        fields[12] = fields[15] = fields[21] = 0;
        string destination = null;
        string temporary = null;
        try
        {
            if (!IsWindow(client)) throw new IOException("InstallShield client window is unavailable.");
            if ((fields[26] & 3) != 0)
                throw new NotSupportedException("Archive creation and append modes are not supported.");
            destination = ReadName(target);
            currentSource = ReadName(source);
            string directory = Path.GetDirectoryName(Path.GetFullPath(destination));
            temporary = Path.Combine(directory, ".lzwserv-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (VolumeStream input = new VolumeStream())
            using (FileStream output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (CountingStream counted = new CountingStream(output))
                {
                    if ((fields[16] & 0x10) != 0) CopyUncompressed(input, counted);
                    else new DclDecoder(input, counted, Int32.MaxValue).Decode();
                }
            }
            if (File.Exists(destination)) File.Replace(temporary, destination, null);
            else File.Move(temporary, destination);
            temporary = null;
            SendProgress(0x6d0, 100);
            fields[8] = 0x20;
            fields[21] = 0;
        }
        catch (Exception ex)
        {
            Log(ex);
            fields[8] = 0x10;
            fields[21] = unchecked((uint)-37);
            if (temporary != null)
            {
                try { File.Delete(temporary); }
                catch (IOException deleteError) { Log(deleteError); }
                catch (UnauthorizedAccessException deleteError) { Log(deleteError); }
            }
        }
        try
        {
            if (IsWindow(client))
            {
                SendFields();
                if (!PostMessage(client, Finished, IntPtr.Zero, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }
        catch (Exception ex) { Log(ex); }
        busy = false;
        PostQuitMessage(cancelled ? 1 : 0);
    }

    private static void CopyUncompressed(Stream input, Stream output)
    {
        long remaining = fields[9];
        byte[] buffer = new byte[4096];
        while (remaining > 0)
        {
            int count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
            if (count == 0) throw new EndOfStreamException("Truncated uncompressed data.");
            output.Write(buffer, 0, count);
            remaining -= count;
        }
    }

    private static void SendFields()
    {
        for (int i = 1; i <= 30; i++)
        {
            uint value = fields[i];
            switch (i)
            {
                case 1: case 3: case 4: case 5: case 6: case 7: case 25:
                    value &= 0xffff; break;
                case 8: case 19: case 20: case 21: case 23: case 26: case 27: case 28:
                    value = unchecked((uint)(int)(short)value); break;
                case 16: case 17: value &= 0xffff; break;
                case 18: value &= 0xff; break;
            }
            SendMessage(client, SetValue, new IntPtr(i), new IntPtr(unchecked((int)value)));
        }
        SendString(SourceString, source);
        SendString(TargetString, target);
    }

    private static void SendProgress(uint message, uint percent)
    {
        IntPtr progress = new IntPtr(unchecked((int)fields[7]));
        if (IsWindow(progress))
            SendMessage(progress, message, new IntPtr((int)Math.Min(percent, 100U)), IntPtr.Zero);
    }

    private static void SendString(uint message, byte[] value)
    {
        int length = Array.IndexOf(value, (byte)0);
        if (length < 0) throw new InvalidDataException("Unterminated filename.");
        SendMessage(client, ResetString, IntPtr.Zero, IntPtr.Zero);
        for (int offset = 0; offset < length; offset += 4)
        {
            int count = Math.Min(4, length - offset);
            uint packed = 0;
            for (int i = 0; i < count; i++) packed |= (uint)value[offset + i] << (8 * i);
            SendMessage(client, message, new IntPtr(count), new IntPtr(unchecked((int)packed)));
        }
        SendMessage(client, EndString, new IntPtr((int)message), new IntPtr(length));
    }

    private static void Log(Exception ex)
    {
        try
        {
            string path = Path.Combine(Path.GetTempPath(), "lzwserv32-error.log");
            File.AppendAllText(path, DateTime.UtcNow.ToString("o") + " " + ex + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Trace.TraceError(ex.ToString());
    }

    private sealed class VolumeStream : Stream
    {
        private FileStream file;
        internal VolumeStream() { Open(); }
        private void Open()
        {
            file = new FileStream(currentSource, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            file.Seek(fields[10], SeekOrigin.Begin);
        }
        public override int ReadByte()
        {
            if ((totalRead & 4095) == 0)
            {
                Pump();
                while (paused) { Thread.Sleep(10); Pump(); }
            }
            if (totalRead == fields[11])
            {
                file.Dispose();
                file = null;
                WaitForVolume();
                currentSource = ReadName(source);
                Open();
            }
            if (totalRead > fields[11]) throw new InvalidDataException("Invalid volume length.");
            int b = file.ReadByte();
            if (b < 0) throw new EndOfStreamException("Archive volume is truncated.");
            totalRead++;
            fields[12] = unchecked((uint)totalRead);
            fields[29] = unchecked(fields[29] + 1);
            if (totalRead % 5000 == 0)
            {
                if (fields[9] != 0)
                    SendProgress(0x6d0, (uint)Math.Min(100L, totalRead * 100 / fields[9]));
                if (fields[30] != 0)
                    SendProgress(0x6d1, (uint)Math.Min(100L, (long)fields[29] * 100 / fields[30]));
            }
            return b;
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = 0;
            while (read < count) { buffer[offset + read] = (byte)ReadByte(); read++; }
            return read;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && file != null) file.Dispose();
            base.Dispose(disposing);
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }

    private sealed class CountingStream : Stream
    {
        private readonly Stream output;
        internal CountingStream(Stream output) { this.output = output; }
        public override void WriteByte(byte value)
        {
            output.WriteByte(value);
            totalWritten++;
            fields[15] = unchecked((uint)totalWritten);
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            output.Write(buffer, offset, count);
            totalWritten += count;
            fields[15] = unchecked((uint)totalWritten);
        }
        public override bool CanRead { get { return false; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return true; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { output.Flush(); }
        public override int Read(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
    }
}
