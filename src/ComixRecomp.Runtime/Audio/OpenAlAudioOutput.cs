using ComixRecomp.Sound;
using Silk.NET.OpenAL;

namespace ComixRecomp.Runtime.Audio;

/// <summary>Streams stereo PCM audio through OpenAL Soft via an 8-buffer queue without silence-click artifacts.</summary>
public sealed unsafe class OpenAlAudioOutput : IDisposable
{
    private const int BufferCount = 8;
    private const int ChunkFrames = 512;

    private readonly ALContext? _alc;
    private readonly AL? _al;
    private Device* _device;
    private Context* _context;
    private uint _source;
    private readonly uint[] _buffers = new uint[BufferCount];
    private readonly int _sampleRate;
    private readonly short[] _pcm = new short[ChunkFrames * 2];
    private readonly float[] _floatBuf = new float[ChunkFrames * 2];
    private bool _disposed;
    private int _queuedInit;

    public bool IsAvailable { get; }
    public string? ErrorMessage { get; }

    public OpenAlAudioOutput(int sampleRate)
    {
        _sampleRate = sampleRate;

        try
        {
            try { _alc = ALContext.GetApi(true); _al = AL.GetApi(true); }
            catch { _alc = ALContext.GetApi(false); _al = AL.GetApi(false); }

            _device = _alc.OpenDevice(null);
            if (_device == null) { ErrorMessage = "OpenAL failed to open audio device."; return; }
            _context = _alc.CreateContext(_device, null);
            if (_context == null) { ErrorMessage = "OpenAL failed to create context."; return; }
            _alc.MakeContextCurrent(_context);

            _source = _al.GenSource();
            fixed (uint* bp = _buffers)
                _al.GenBuffers(BufferCount, bp);

            IsAvailable = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            IsAvailable = false;
        }
    }

    public void Pause()
    {
        if (IsAvailable && _al != null && !_disposed)
            _al.SourcePause(_source);
    }

    public void Resume()
    {
        if (!IsAvailable || _al == null || _disposed) return;
        _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int queued);
        if (queued > 0) _al.SourcePlay(_source);
    }

    public void Submit(SoundSystem sound)
    {
        if (!IsAvailable || _al == null || _disposed) return;

        // Keep maximum audio lag bounded (~128ms) with headroom for OS frame jitter
        if (sound.AvailableSamples > 6144)
            sound.TrimBuffer(3072);

        // Initial pre-buffer fill (up to 4 full 512-frame chunks)
        while (_queuedInit < 4 && sound.AvailableSamples >= ChunkFrames)
        {
            int frames = sound.ReadSamples(_floatBuf);
            if (frames <= 0) break;
            uint buf = _buffers[_queuedInit++];
            UploadBuffer(buf, frames);
            _al.SourceQueueBuffers(_source, 1, &buf);
        }
        if (_queuedInit == 4)
        {
            _al.GetSourceProperty(_source, GetSourceInteger.SourceState, out int initState);
            if ((SourceState)initState != SourceState.Playing)
                _al.SourcePlay(_source);
        }

        // Refill remaining free slots once priming completes
        if (_queuedInit < BufferCount && _queuedInit >= 4)
        {
            while (_queuedInit < BufferCount && sound.AvailableSamples >= ChunkFrames)
            {
                int frames = sound.ReadSamples(_floatBuf);
                if (frames <= 0) break;
                uint buf = _buffers[_queuedInit++];
                UploadBuffer(buf, frames);
                _al.SourceQueueBuffers(_source, 1, &buf);
            }
        }

        _al.GetSourceProperty(_source, GetSourceInteger.BuffersProcessed, out int processed);
        while (processed > 0 && sound.AvailableSamples >= ChunkFrames)
        {
            uint buf = 0;
            _al.SourceUnqueueBuffers(_source, 1, &buf);
            processed--;

            int frames = sound.ReadSamples(_floatBuf);
            if (frames > 0)
            {
                UploadBuffer(buf, frames);
                _al.SourceQueueBuffers(_source, 1, &buf);
            }
        }

        _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int queued);
        if (queued > 0)
        {
            _al.GetSourceProperty(_source, GetSourceInteger.SourceState, out int state);
            if ((SourceState)state != SourceState.Playing)
                _al.SourcePlay(_source);
        }
    }

    private void UploadBuffer(uint buf, int frames)
    {
        int samples = frames * 2;
        for (int i = 0; i < samples; i++)
            _pcm[i] = (short)Math.Clamp(_floatBuf[i] * 32767f, -32768f, 32767f);

        fixed (short* p = _pcm)
            _al!.BufferData(buf, BufferFormat.Stereo16, p, samples * sizeof(short), _sampleRate);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_al != null && _source != 0)
        {
            _al.SourceStop(_source);
            _al.DeleteSource(_source);
            fixed (uint* bp = _buffers)
                _al.DeleteBuffers(BufferCount, bp);
        }
        if (_alc != null)
        {
            if (_context != null)
            {
                _alc.MakeContextCurrent(null);
                _alc.DestroyContext(_context);
            }
            if (_device != null) _alc.CloseDevice(_device);
        }
        _al?.Dispose();
        _alc?.Dispose();
    }
}
