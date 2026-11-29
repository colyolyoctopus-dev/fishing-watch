using System.Runtime.InteropServices;
using NAudio.Wave;

namespace FishingListener;

public sealed class ProcessAudioCapture(int processId) : IWaveIn
{
    private readonly ManualResetEvent stop = new(false);
    private Thread? worker;
    public WaveFormat WaveFormat { get; set; } = new WaveFormat(44100, 16, 2);
    public event EventHandler<WaveInEventArgs>? DataAvailable;
    public event EventHandler<StoppedEventArgs>? RecordingStopped;

    public void StartRecording()
    {
        worker = new Thread(Capture) { IsBackground = true, Name = "Audio capture" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    public void StopRecording() => stop.Set();

    public void Dispose()
    {
        StopRecording();
        if (worker is null || worker.Join(TimeSpan.FromSeconds(3)))
        {
            try { stop.Dispose(); }
            catch (ObjectDisposedException) { }
        }
        // If the worker is still running, leave the stop event for it to observe.
        worker = null;
    }

    private void Capture()
    {
        Exception? error = null;
        try { ReadAudio(); }
        catch (Exception failure) { error = failure; }
        RecordingStopped?.Invoke(this, new StoppedEventArgs(error));
    }

    private void ReadAudio()
    {
        var parameters = new ActivationParameters { Type = 1, ProcessId = processId };
        nint payload = Marshal.AllocHGlobal(Marshal.SizeOf<ActivationParameters>());
        IAudioClientNative? client = null;
        IAudioCaptureClientNative? capture = null;
        IActivateOperation? operation = null;
        try
        {
            Marshal.StructureToPtr(parameters, payload, false);
            var variant = new BlobVariant { Type = 65, Size = Marshal.SizeOf<ActivationParameters>(), Data = payload };
            var completion = new ActivationCompletion();
            Guid clientId = typeof(IAudioClientNative).GUID;
            Marshal.ThrowExceptionForHR(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref clientId, ref variant, completion, out operation));
            client = completion.Result.Task.WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
            if (stop.WaitOne(0))
                return;
            using var ready = new AutoResetEvent(false);
            client.Initialize(0, 0x00060000, 0, 0, WaveFormat, nint.Zero);
            client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
            Guid captureId = typeof(IAudioCaptureClientNative).GUID;
            client.GetService(ref captureId, out object service);
            capture = (IAudioCaptureClientNative)service;
            byte[] bytes = [];
            client.Start();
            try
            {
                WaitHandle[] handles = [stop, ready];
                while (WaitHandle.WaitAny(handles) == 1)
                {
                    capture.GetNextPacketSize(out uint available);
                    while (available > 0 && !stop.WaitOne(0))
                    {
                        capture.GetBuffer(out nint data, out uint frames, out uint flags, out _, out _);
                        int length = checked((int)frames * WaveFormat.BlockAlign);
                        try
                        {
                            if (bytes.Length < length)
                                bytes = new byte[length];
                            if ((flags & 2) != 0)
                                Array.Clear(bytes, 0, length);
                            else
                                Marshal.Copy(data, bytes, 0, length);
                        }
                        finally { capture.ReleaseBuffer(frames); }

                        DataAvailable?.Invoke(this, new WaveInEventArgs(bytes, length));
                        capture.GetNextPacketSize(out available);
                    }
                }
            }
            finally { client.Stop(); }
        }
        finally
        {
            if (capture is not null) Marshal.ReleaseComObject(capture);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (operation is not null) Marshal.ReleaseComObject(operation);
            Marshal.FreeHGlobal(payload);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationParameters { public int Type, ProcessId, Mode; }

    [StructLayout(LayoutKind.Explicit)]
    private struct BlobVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public int Size;
        [FieldOffset(16)] public nint Data;
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class ActivationCompletion : IActivateCompletion, IAgileObject
    {
        public TaskCompletionSource<IAudioClientNative> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ActivateCompleted(IActivateOperation operation)
        {
            try
            {
                operation.GetActivateResult(out int result, out object native);
                Marshal.ThrowExceptionForHR(result);
                Result.TrySetResult((IAudioClientNative)native);
            }
            catch (Exception error) { Result.TrySetException(error); }
            return 0;
        }
    }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAgileObject { }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateOperation
    {
        void GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object native);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IActivateCompletion
    {
        [PreserveSig] int ActivateCompleted(IActivateOperation operation);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClientNative
    {
        void Initialize(int shareMode, uint flags, long duration, long periodicity, [In] WaveFormat format, nint session);
        void GetBufferSize(out uint frames);
        void GetStreamLatency(out long latency);
        void GetCurrentPadding(out uint frames);
        void IsFormatSupported(int shareMode, nint format, nint closest);
        void GetMixFormat(out nint format);
        void GetDevicePeriod(out long normal, out long minimum);
        void Start();
        void Stop();
        void Reset();
        void SetEventHandle(nint handle);
        void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClientNative
    {
        void GetBuffer(out nint data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        void ReleaseBuffer(uint frames);
        void GetNextPacketSize(out uint frames);
    }

    [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ActivateAudioInterfaceAsync(string device, ref Guid iid, ref BlobVariant parameters,
        IActivateCompletion completion, out IActivateOperation operation);
}


