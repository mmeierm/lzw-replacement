using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal sealed class ServerProbe : NativeWindow, IDisposable
{
    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    private readonly uint ack = RegisterWindowMessage("LZW_SERVER_ACK_SE");
    private readonly uint[] fields = new uint[31];
    private bool ready, done, handoff;
    private IntPtr server;
    private string source;
    private int startOffset, secondOffset, secondLength;

    private ServerProbe()
    {
        CreateHandle(new CreateParams());
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == ack) ready = true;
        else if (message.Msg == 0x46f)
        {
            int index = message.WParam.ToInt32();
            if (index >= 1 && index <= 30) fields[index] = unchecked((uint)message.LParam.ToInt32());
        }
        else if (message.Msg == 0x65d)
        {
            handoff = true;
            SendValue(8, 2);
            SendValue(10, (uint)secondOffset);
            SendValue(11, (uint)(secondOffset - startOffset + secondLength));
            SendString(0x472, source);
            PostMessage(server, 0x658, IntPtr.Zero, IntPtr.Zero);
        }
        else if (message.Msg == 0x65e) done = true;
        base.WndProc(ref message);
    }

    private void SendValue(int index, uint value)
    {
        SendMessage(server, 0x46f, new IntPtr(index), new IntPtr(unchecked((int)value)));
    }

    private void SendString(int type, string text)
    {
        byte[] bytes = System.Text.Encoding.Default.GetBytes(text);
        SendMessage(server, 0x471, IntPtr.Zero, IntPtr.Zero);
        for (int offset = 0; offset < bytes.Length; offset += 4)
        {
            int count = Math.Min(4, bytes.Length - offset);
            uint value = 0;
            for (int i = 0; i < count; i++) value |= (uint)bytes[offset + i] << (8 * i);
            SendMessage(server, (uint)type, new IntPtr(count), new IntPtr(unchecked((int)value)));
        }
        SendMessage(server, 0x474, new IntPtr(type), new IntPtr(bytes.Length));
    }

    private void Wait(Func<bool> condition, int milliseconds)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (!condition())
        {
            Application.DoEvents();
            if (timer.ElapsedMilliseconds > milliseconds) throw new Exception("Timed out.");
            Thread.Sleep(2);
        }
    }

    private void RunCase(string name, string input, string output, string reference,
        int offset, int firstLength, int nextLength, bool shouldSucceed, bool raw)
    {
        source = input;
        startOffset = offset;
        secondOffset = offset + firstLength;
        secondLength = nextLength;
        done = handoff = false;
        Array.Clear(fields, 0, fields.Length);
        SendValue(8, 1);
        SendValue(9, (uint)(firstLength + nextLength));
        SendValue(10, (uint)offset);
        SendValue(11, (uint)firstLength);
        SendValue(16, raw ? 0x10U : 0U);
        SendValue(26, 0);
        SendString(0x472, input);
        SendString(0x473, output);
        if (!PostMessage(server, 0x658, IntPtr.Zero, IntPtr.Zero)) throw new Exception("Post failed.");
        Wait(delegate { return done; }, 30000);
        if (((fields[8] & 0x20) != 0) != shouldSucceed) throw new Exception(name + ": wrong status");
        if (shouldSucceed)
        {
            byte[] actual = File.ReadAllBytes(output), expected = File.ReadAllBytes(reference);
            if (actual.Length != expected.Length) throw new Exception(name + ": wrong length");
            for (int i = 0; i < actual.Length; i++)
                if (actual[i] != expected[i]) throw new Exception(name + ": mismatch at " + i);
        }
        if ((nextLength > 0) != handoff) throw new Exception(name + ": wrong volume handoff");
        Console.WriteLine(name + " passed.");
    }

    public void Dispose() { DestroyHandle(); }

    private void RunServerCase(string executable, int id, string name, string input,
        string output, string reference, int offset, int firstLength, int nextLength, bool shouldSucceed, bool raw)
    {
        ready = false;
        server = IntPtr.Zero;
        using (Process process = Process.Start(executable, id.ToString()))
        {
            try
            {
                Wait(delegate { return ready; }, 10000);
                server = FindWindow("LZWServer", "LZWServer-" + id);
                if (server == IntPtr.Zero) throw new Exception("Server window not found.");
                SendMessage(server, 0x65c, IntPtr.Zero, Handle);
                RunCase(name, input, output, reference, offset, firstLength, nextLength, shouldSucceed, raw);
                if (!process.WaitForExit(5000)) throw new Exception(name + ": server did not exit.");
            }
            finally
            {
                if (!process.HasExited)
                {
                    if (server != IntPtr.Zero) PostMessage(server, 0x659, IntPtr.Zero, IntPtr.Zero);
                    if (!process.WaitForExit(5000)) { process.Kill(); process.WaitForExit(); }
                }
            }
        }
    }

    private static int Main(string[] args)
    {
        if (args.Length != 5) throw new ArgumentException("Expected server, two archives and two reference paths.");
        string output = Path.Combine(Environment.CurrentDirectory, "server-probe-output.tmp");
        using (ServerProbe probe = new ServerProbe())
        {
            try
            {
                probe.RunServerCase(args[0], 875126, "single-volume extraction",
                    args[1], output, args[2], 856, 544102, 0, true, false);
                probe.RunServerCase(args[0], 875127, "multi-volume handoff",
                    args[1], output, args[2], 856, 20000, 524102, true, false);
                probe.RunServerCase(args[0], 875129, "second archive extraction",
                    args[3], output, args[4], 1006983, 224939, 0, true, false);
                int rawLength = checked((int)new FileInfo(args[4]).Length);
                probe.RunServerCase(args[0], 875130, "uncompressed copy",
                    args[4], output, args[4], 0, rawLength, 0, true, true);
                File.WriteAllText(output, "preserve");
                probe.RunServerCase(args[0], 875128, "invalid stream",
                    args[1], output, args[2], 0, 100, 0, false, false);
                if (File.ReadAllText(output) != "preserve") throw new Exception("Destination was damaged.");
                Console.WriteLine("failed extraction preserved existing destination.");
                return 0;
            }
            finally
            {
                if (File.Exists(output)) File.Delete(output);
            }
        }
    }
}
