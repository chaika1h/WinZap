using System.Runtime.InteropServices;
using System.Text;

namespace WinZap;

/// <summary>Numbers going into a model or coming out: float[] or long[].</summary>
internal sealed record Tensor(string Name, Array Data, long[] Shape);

/// <summary>onnxruntime.dll, as far as <see cref="TinyAsr"/> needs it. Its C
/// interface is a table of functions that is only ever added to at its end, so
/// a function's place in it is the same in every version.</summary>
internal sealed unsafe class OnnxRuntime
{
    // Older than the one sherpa-onnx brings, and all that is used is in it.
    private const uint TableVersion = 17;

    private const int GetErrorMessage = 2;
    private const int CreateEnv = 3;
    private const int CreateSessionFromArray = 8;
    private const int RunSession = 9;
    private const int CreateSessionOptions = 10;
    private const int SetSessionExecutionMode = 13;
    private const int DisableMemPattern = 17;
    private const int DisableCpuMemArena = 19;
    private const int SetIntraOpNumThreads = 24;
    private const int SetInterOpNumThreads = 25;
    private const int SessionGetInputCount = 30;
    private const int SessionGetOutputCount = 31;
    private const int SessionGetInputName = 36;
    private const int SessionGetOutputName = 37;
    private const int CreateTensorWithDataAsOrtValue = 49;
    private const int GetTensorMutableData = 51;
    private const int GetTensorElementType = 60;
    private const int GetDimensionsCount = 61;
    private const int GetDimensions = 62;
    private const int GetTensorTypeAndShape = 65;
    private const int CreateCpuMemoryInfo = 69;
    private const int AllocatorFree = 76;
    private const int GetAllocatorWithDefaultOptions = 78;
    private const int ReleaseStatus = 93;
    private const int ReleaseValue = 96;
    private const int ReleaseTensorTypeAndShapeInfo = 99;
    private const int ReleaseSessionOptions = 100;
    private const int AddSessionConfigEntry = 130;

    private const int Parallel = 1;
    private const int Warnings = 2;
    private const int ArenaAllocator = 1;
    private const int DefaultMemory = 0;
    private const int Float = 1;
    private const int Int64 = 7;

    private readonly nint* _table;
    private readonly nint _env;
    private readonly nint _memory;
    private readonly nint _allocator;

    /// <param name="library">onnxruntime.dll, loaded.</param>
    public OnnxRuntime(nint library)
    {
        nint* versions = ((delegate* unmanaged[Cdecl]<nint*>)NativeLibrary.GetExport(library, "OrtGetApiBase"))();
        _table = ((delegate* unmanaged[Stdcall]<uint, nint*>)versions[0])(TableVersion);
        if (_table is null)
        {
            throw new InvalidOperationException("This onnxruntime.dll has another interface.");
        }
        nint made;
        fixed (byte* name = "WinZap\0"u8)
        {
            Check(((delegate* unmanaged[Stdcall]<int, byte*, nint*, nint>)_table[CreateEnv])(Warnings, name, &made));
            _env = made;
        }
        Check(((delegate* unmanaged[Stdcall]<int, int, nint*, nint>)_table[CreateCpuMemoryInfo])(ArenaAllocator, DefaultMemory, &made));
        _memory = made;
        Check(((delegate* unmanaged[Stdcall]<nint*, nint>)_table[GetAllocatorWithDefaultOptions])(&made));
        _allocator = made;
    }

    private void Check(nint status)
    {
        if (status == 0)
        {
            return;
        }
        byte* message = ((delegate* unmanaged[Stdcall]<nint, byte*>)_table[GetErrorMessage])(status);
        string said = Marshal.PtrToStringUTF8((nint)message) ?? "";
        Release(ReleaseStatus, status);
        throw new InvalidOperationException($"onnxruntime: {said}");
    }

    private void Release(int function, nint what)
    {
        if (what != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, void>)_table[function])(what);
        }
    }

    /// <summary>A model, and what goes into it and comes out by name. It stays
    /// until the process ends.</summary>
    /// <param name="model">Its file.</param>
    /// <param name="large">One of thousands of steps, run once for a part of a
    /// recording rather than for every piece of a word.</param>
    public nint Load(byte[] model, bool large, out string[] inputs, out string[] outputs)
    {
        nint options, session;
        Check(((delegate* unmanaged[Stdcall]<nint*, nint>)_table[CreateSessionOptions])(&options));
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, int, nint>)_table[SetIntraOpNumThreads])(options, 1));
            Check(((delegate* unmanaged[Stdcall]<nint, int, nint>)_table[SetInterOpNumThreads])(options, large ? 2 : 1));
            if (large)
            {
                // To run it one step after the other, onnxruntime 1.28 plans at
                // each loading which step can have another's memory, for
                // seconds: longer than writing out most messages takes. Run
                // the parallel way, for which it wants two threads, it doesn't.
                Check(((delegate* unmanaged[Stdcall]<nint, int, nint>)_table[SetSessionExecutionMode])(options, Parallel));
                fixed (byte* waiting = "session.inter_op.allow_spinning\0"u8, idle = "0\0"u8)
                {
                    Check(((delegate* unmanaged[Stdcall]<nint, byte*, byte*, nint>)_table[AddSessionConfigEntry])(options, waiting, idle));
                }
            }
            // What one recording needed isn't kept for the next, which is of
            // another length.
            Check(((delegate* unmanaged[Stdcall]<nint, nint>)_table[DisableMemPattern])(options));
            Check(((delegate* unmanaged[Stdcall]<nint, nint>)_table[DisableCpuMemArena])(options));
            fixed (byte* bytes = model)
            {
                Check(((delegate* unmanaged[Stdcall]<nint, byte*, nuint, nint, nint*, nint>)_table[CreateSessionFromArray])(
                    _env, bytes, (nuint)model.Length, options, &session));
            }
        }
        finally
        {
            Release(ReleaseSessionOptions, options);
        }
        inputs = Names(session, SessionGetInputCount, SessionGetInputName);
        outputs = Names(session, SessionGetOutputCount, SessionGetOutputName);
        return session;
    }

    private string[] Names(nint session, int counting, int naming)
    {
        nuint count;
        Check(((delegate* unmanaged[Stdcall]<nint, nuint*, nint>)_table[counting])(session, &count));
        var names = new string[(int)count];
        for (int i = 0; i < names.Length; i++)
        {
            nint name;
            Check(((delegate* unmanaged[Stdcall]<nint, nuint, nint, nint*, nint>)_table[naming])(session, (nuint)i, _allocator, &name));
            names[i] = Marshal.PtrToStringUTF8(name) ?? "";
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint>)_table[AllocatorFree])(_allocator, name));
        }
        return names;
    }

    /// <summary>What a model makes of these. Several threads may ask one at
    /// the same time.</summary>
    public Tensor[] Run(nint session, Tensor[] inputs, string[] outputs)
    {
        var held = new List<GCHandle>();
        nint* given = stackalloc nint[inputs.Length];
        nint* made = stackalloc nint[outputs.Length];
        nint* inputNames = stackalloc nint[inputs.Length];
        nint* outputNames = stackalloc nint[outputs.Length];
        new Span<nint>(given, inputs.Length).Clear();
        new Span<nint>(made, outputs.Length).Clear();
        nint Hold(object what)
        {
            GCHandle handle = GCHandle.Alloc(what, GCHandleType.Pinned);
            held.Add(handle);
            return handle.AddrOfPinnedObject();
        }
        try
        {
            for (int i = 0; i < inputs.Length; i++)
            {
                (string name, Array data, long[] shape) = inputs[i];
                bool whole = data is long[];
                inputNames[i] = Hold(Encoding.UTF8.GetBytes(name + '\0'));
                nint value;
                Check(((delegate* unmanaged[Stdcall]<nint, nint, nuint, nint, nuint, int, nint*, nint>)_table[CreateTensorWithDataAsOrtValue])(
                    _memory, Hold(data), (nuint)data.Length * (nuint)(whole ? sizeof(long) : sizeof(float)),
                    Hold(shape), (nuint)shape.Length, whole ? Int64 : Float, &value));
                given[i] = value;
            }
            for (int i = 0; i < outputs.Length; i++)
            {
                outputNames[i] = Hold(Encoding.UTF8.GetBytes(outputs[i] + '\0'));
            }
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, nint*, nuint, nint*, nuint, nint*, nint>)_table[RunSession])(
                session, 0, inputNames, given, (nuint)inputs.Length, outputNames, (nuint)outputs.Length, made));
            var results = new Tensor[outputs.Length];
            for (int i = 0; i < results.Length; i++)
            {
                results[i] = Read(outputs[i], made[i]);
            }
            return results;
        }
        finally
        {
            for (int i = 0; i < inputs.Length; i++)
            {
                Release(ReleaseValue, given[i]);
            }
            for (int i = 0; i < outputs.Length; i++)
            {
                Release(ReleaseValue, made[i]);
            }
            held.ForEach(handle => handle.Free());
        }
    }

    private Tensor Read(string name, nint value)
    {
        nint about;
        Check(((delegate* unmanaged[Stdcall]<nint, nint*, nint>)_table[GetTensorTypeAndShape])(value, &about));
        long[] shape;
        int type;
        try
        {
            nuint dimensions;
            Check(((delegate* unmanaged[Stdcall]<nint, int*, nint>)_table[GetTensorElementType])(about, &type));
            Check(((delegate* unmanaged[Stdcall]<nint, nuint*, nint>)_table[GetDimensionsCount])(about, &dimensions));
            shape = new long[(int)dimensions];
            fixed (long* sizes = shape)
            {
                Check(((delegate* unmanaged[Stdcall]<nint, long*, nuint, nint>)_table[GetDimensions])(about, sizes, dimensions));
            }
        }
        finally
        {
            Release(ReleaseTensorTypeAndShapeInfo, about);
        }
        nint data;
        Check(((delegate* unmanaged[Stdcall]<nint, nint*, nint>)_table[GetTensorMutableData])(value, &data));
        int count = 1;
        foreach (long size in shape)
        {
            count = checked(count * (int)size);
        }
        return type switch
        {
            Float => new Tensor(name, new ReadOnlySpan<float>((void*)data, count).ToArray(), shape),
            Int64 => new Tensor(name, new ReadOnlySpan<long>((void*)data, count).ToArray(), shape),
            _ => throw new InvalidDataException($"\"{name}\" comes out as numbers of another kind ({type})."),
        };
    }
}

/// <summary>A model's file, loaded.</summary>
internal sealed class OnnxModel
{
    private readonly OnnxRuntime _runtime;
    private readonly nint _session;

    public string[] Inputs { get; }

    public string[] Outputs { get; }

    public OnnxModel(OnnxRuntime runtime, string path, bool large = false)
    {
        _runtime = runtime;
        _session = runtime.Load(File.ReadAllBytes(path), large, out string[] inputs, out string[] outputs);
        Inputs = inputs;
        Outputs = outputs;
    }

    public Tensor[] Run(Tensor[] inputs, string[] outputs) => _runtime.Run(_session, inputs, outputs);
}
