using System.Runtime.InteropServices;

namespace SoundCloudDownloader;

/// <summary>The sample format Media Foundation decodes to: interleaved 32-bit float.</summary>
readonly record struct AudioFormat(int Channels, double SampleRate);

/// <summary>Receives one decoded buffer of interleaved samples.</summary>
delegate void DecodedSamplesHandler(ReadOnlySpan<float> samples, AudioFormat format);

/// <summary>
/// Windows' own media framework, the counterpart of AVFoundation in the Mac app: it decodes AAC
/// and MP3 to float samples and rewrites fragmented MP4 into a regular .m4a, without re-encoding.
/// </summary>
/// <remarks>
/// The COM interfaces are called through their vtables rather than declared as [ComImport]
/// interfaces, which would mean redeclaring all 30 IMFAttributes methods in every derived
/// interface. The slot numbers are the method's position in the interface, counting IUnknown's
/// three methods first (see mfobjects.h and mfreadwrite.h).
/// </remarks>
static unsafe class MediaFoundation
{
    const uint MfVersion = 0x0002_0070; // MF_SDK_VERSION << 16 | MF_API_VERSION
    const uint MfStartupNoSocket = 1;
    const uint FirstAudioStream = 0xFFFF_FFFD;
    const uint AllStreams = 0xFFFF_FFFE;
    const uint ReaderFlagError = 0x1;
    const uint ReaderFlagEndOfStream = 0x2;
    const uint ReaderFlagCurrentMediaTypeChanged = 0x20;
    const int InvalidStreamNumber = unchecked((int)0xC00D_36B3);

    static readonly Guid MajorTypeKey = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid SubtypeKey = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid AudioMajorType = new("73647561-0000-0010-8000-00aa00389b71");
    static readonly Guid FloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");
    static readonly Guid ChannelsKey = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    static readonly Guid SampleRateKey = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    static readonly Guid BitsPerSampleKey = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    static readonly Guid ContainerTypeKey = new("150ff23f-4abc-478b-ac4f-e1916fba1cca");
    static readonly Guid Mpeg4Container = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");
    static readonly Guid DisableConvertersKey = new("98d5b065-1374-4847-8d5d-31520fee7156");

    static readonly Lazy<int> Startup = new(() => MFStartup(MfVersion, MfStartupNoSocket));

    /// <summary>
    /// Runs <paramref name="work"/> on its own thread, with COM set up the way Media Foundation needs it.
    /// Decoding a track takes seconds of CPU, so it must stay off the window's thread anyway.
    /// </summary>
    public static Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellation) =>
        Task.Factory.StartNew(() =>
        {
            var hr = CoInitializeEx(IntPtr.Zero, 0 /* COINIT_MULTITHREADED */);
            try
            {
                EnsureStarted();
                return work();
            }
            finally
            {
                if (hr >= 0)
                {
                    CoUninitialize();
                }
            }
        }, cancellation, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Calls <paramref name="body"/> with every decoded buffer as interleaved 32-bit float samples.</summary>
    public static void Decode(string path, DecodedSamplesHandler body, CancellationToken cancellation)
    {
        var reader = OpenAudio(path);
        var type = IntPtr.Zero;
        try
        {
            // Ask for float, the decoders' native output, so no converter is added. Windows' AAC and MP3
            // decoders clamp it to ±1.0 themselves, so peaks above full scale arrive clipped anyway
            // (see AiffWriter).
            Check(MFCreateMediaType(out type), "create a media type");
            Check(SetGuid(type, MajorTypeKey, AudioMajorType), "describe the audio format");
            Check(SetGuid(type, SubtypeKey, FloatSubtype), "describe the audio format");
            Check(SetCurrentMediaType(reader, FirstAudioStream, type), "decode this audio");
            var format = CurrentFormat(reader);

            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                Check(ReadSample(reader, FirstAudioStream, out var flags, out var sample), "decode this audio");
                try
                {
                    if ((flags & ReaderFlagError) != 0)
                    {
                        throw new AudioFileException("Windows couldn't decode this audio.");
                    }
                    if ((flags & ReaderFlagCurrentMediaTypeChanged) != 0 && CurrentFormat(reader) != format)
                    {
                        throw new AudioFileException("The audio changes format midway, which this app can't convert.");
                    }
                    if (sample != IntPtr.Zero)
                    {
                        WithSampleBytes(sample, bytes => body(MemoryMarshal.Cast<byte, float>(bytes), format));
                    }
                    if ((flags & ReaderFlagEndOfStream) != 0)
                    {
                        return;
                    }
                }
                finally
                {
                    Release(sample);
                }
            }
        }
        finally
        {
            Release(type);
            Release(reader);
        }
    }

    /// <summary>Copies the audio of <paramref name="source"/> into a new, non-fragmented MP4 file, without re-encoding.</summary>
    public static void RemuxToMp4(string source, string destination, CancellationToken cancellation)
    {
        var reader = OpenAudio(source);
        IntPtr nativeType = IntPtr.Zero, attributes = IntPtr.Zero, writer = IntPtr.Zero;
        try
        {
            Check(GetNativeMediaType(reader, FirstAudioStream, 0, out nativeType), "read this audio");
            Check(SetCurrentMediaType(reader, FirstAudioStream, nativeType), "read this audio");

            Check(MFCreateAttributes(out attributes, 2), "create a writer");
            Check(SetGuid(attributes, ContainerTypeKey, Mpeg4Container), "create a writer");
            // Fail rather than silently re-encode if the MP4 writer won't take the stream as it is.
            Check(SetUInt32(attributes, DisableConvertersKey, 1), "create a writer");
            Check(MFCreateSinkWriterFromURL(destination, IntPtr.Zero, attributes, out writer), "create the .m4a file");
            Check(AddStream(writer, nativeType, out var stream), "write AAC into an .m4a file");
            Check(SetInputMediaType(writer, stream, nativeType), "write AAC into an .m4a file");
            Check(BeginWriting(writer), "write the .m4a file");

            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                Check(ReadSample(reader, FirstAudioStream, out var flags, out var sample), "read this audio");
                try
                {
                    if ((flags & ReaderFlagError) != 0)
                    {
                        throw new AudioFileException("Windows couldn't read this audio.");
                    }
                    if (sample != IntPtr.Zero)
                    {
                        Check(WriteSample(writer, stream, sample), "write the .m4a file");
                    }
                    if ((flags & ReaderFlagEndOfStream) != 0)
                    {
                        break;
                    }
                }
                finally
                {
                    Release(sample);
                }
            }
            Check(FinalizeWriting(writer), "finish the .m4a file");
        }
        finally
        {
            Release(writer);
            Release(attributes);
            Release(nativeType);
            Release(reader);
        }
    }

    /// <summary>A source reader with only the first audio stream selected.</summary>
    static IntPtr OpenAudio(string path)
    {
        Check(MFCreateSourceReaderFromURL(path, IntPtr.Zero, out var reader), "read this audio file");
        try
        {
            Check(SetStreamSelection(reader, AllStreams, false), "read this audio file");
            var hr = SetStreamSelection(reader, FirstAudioStream, true);
            if (hr == InvalidStreamNumber)
            {
                throw AudioFileException.NoAudio();
            }
            Check(hr, "read this audio file");
            return reader;
        }
        catch
        {
            Release(reader);
            throw;
        }
    }

    static AudioFormat CurrentFormat(IntPtr reader)
    {
        Check(GetCurrentMediaType(reader, FirstAudioStream, out var type), "decode this audio");
        try
        {
            Check(GetUInt32(type, ChannelsKey, out var channels), "decode this audio");
            Check(GetUInt32(type, SampleRateKey, out var sampleRate), "decode this audio");
            Check(GetUInt32(type, BitsPerSampleKey, out var bits), "decode this audio");
            if (channels == 0 || sampleRate == 0 || bits != 32)
            {
                throw AudioFileException.NoAudio();
            }
            return new AudioFormat((int)channels, sampleRate);
        }
        finally
        {
            Release(type);
        }
    }

    delegate void BytesAction(ReadOnlySpan<byte> bytes);

    static void WithSampleBytes(IntPtr sample, BytesAction action)
    {
        IntPtr buffer;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(sample, 41))(sample, &buffer), "decode this audio"); // IMFSample::ConvertToContiguousBuffer
        try
        {
            byte* data;
            uint maxLength, length;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buffer, 3))(buffer, &data, &maxLength, &length), "decode this audio"); // IMFMediaBuffer::Lock
            try
            {
                action(new ReadOnlySpan<byte>(data, (int)length));
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(buffer, 4))(buffer); // IMFMediaBuffer::Unlock
            }
        }
        finally
        {
            Release(buffer);
        }
    }

    static void EnsureStarted()
    {
        int hr;
        try
        {
            hr = Startup.Value;
        }
        catch (DllNotFoundException)
        {
            throw MissingMediaFoundation();
        }
        catch (EntryPointNotFoundException)
        {
            throw MissingMediaFoundation();
        }
        if (hr < 0)
        {
            throw MissingMediaFoundation();
        }
    }

    static AudioFileException MissingMediaFoundation() =>
        new("Windows Media Foundation isn't available. On Windows N editions, install the Media Feature Pack from Windows' optional features.");

    static void Check(int hr, string action)
    {
        if (hr < 0)
        {
            throw new AudioFileException($"Windows couldn't {action} (error 0x{hr:X8}).");
        }
    }

    // Vtable plumbing

    static void* Slot(IntPtr instance, int index) => (*(void***)instance)[index];

    static void Release(IntPtr instance)
    {
        if (instance != IntPtr.Zero)
        {
            ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(instance, 2))(instance); // IUnknown::Release
        }
    }

    // IMFAttributes (also the base of IMFMediaType and IMFSample)
    static int GetUInt32(IntPtr attributes, Guid key, out uint value)
    {
        uint result;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Slot(attributes, 7))(attributes, &key, &result);
        value = result;
        return hr;
    }

    static int SetUInt32(IntPtr attributes, Guid key, uint value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(attributes, 21))(attributes, &key, value);

    static int SetGuid(IntPtr attributes, Guid key, Guid value) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(attributes, 24))(attributes, &key, &value);

    // IMFSourceReader
    static int SetStreamSelection(IntPtr reader, uint stream, bool selected) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Slot(reader, 4))(reader, stream, selected ? 1 : 0);

    static int GetNativeMediaType(IntPtr reader, uint stream, uint index, out IntPtr type)
    {
        IntPtr result;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Slot(reader, 5))(reader, stream, index, &result);
        type = result;
        return hr;
    }

    static int GetCurrentMediaType(IntPtr reader, uint stream, out IntPtr type)
    {
        IntPtr result;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(reader, 6))(reader, stream, &result);
        type = result;
        return hr;
    }

    static int SetCurrentMediaType(IntPtr reader, uint stream, IntPtr type) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint*, IntPtr, int>)Slot(reader, 7))(reader, stream, null, type);

    static int ReadSample(IntPtr reader, uint stream, out uint flags, out IntPtr sample)
    {
        uint actualStream, streamFlags;
        long timestamp;
        IntPtr result;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Slot(reader, 9))(reader, stream, 0, &actualStream, &streamFlags, &timestamp, &result);
        flags = streamFlags;
        sample = hr >= 0 ? result : IntPtr.Zero;
        return hr;
    }

    // IMFSinkWriter
    static int AddStream(IntPtr writer, IntPtr type, out uint stream)
    {
        uint result;
        var hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)Slot(writer, 3))(writer, type, &result);
        stream = result;
        return hr;
    }

    static int SetInputMediaType(IntPtr writer, uint stream, IntPtr type) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(writer, 4))(writer, stream, type, IntPtr.Zero);

    static int BeginWriting(IntPtr writer) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(writer, 5))(writer);

    static int WriteSample(IntPtr writer, uint stream, IntPtr sample) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Slot(writer, 6))(writer, stream, sample);

    static int FinalizeWriting(IntPtr writer) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(writer, 11))(writer); // IMFSinkWriter::Finalize

    [DllImport("mfplat.dll")]
    static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll")]
    static extern int MFCreateMediaType(out IntPtr type);

    [DllImport("mfplat.dll")]
    static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);

    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr writer);

    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    static extern void CoUninitialize();
}
