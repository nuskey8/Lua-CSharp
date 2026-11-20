using System.Buffers;
using System.Runtime.CompilerServices;
using Lua.CodeAnalysis.Compilation;
using Lua.Internal;
using Lua.Internal.CompilerServices;
using Lua.IO;
using Lua.Runtime;

// ReSharper disable MethodHasAsyncOverloadWithCancellation

namespace Lua;

public static class LuaStateExtensions
{
    /// <summary>
    /// Loads a host module. Its name and text source are .NET text; byte source is
    /// preserved. In byte-string mode, text source is encoded as UTF-8 before parsing.
    /// </summary>
    public static LuaClosure Load(this LuaState state, LuaModule module)
    {
        return module.Type == LuaModuleType.Bytes
            ? state.Load(module.ReadBytes(), module.Name)
            : state.Load(module.ReadText(), module.Name);
    }

    // It *could* throw multiple exceptions due to `state.GlobalState.Platform.FileSystem.Open`.
    // However, these exceptions vary based on the implementing interface, so probably best to
    // omit them here.
    /// <summary>Loads a file whose name is .NET text, or standard input when null.</summary>
    /// <exception cref="LuaCompileException"></exception>
    /// <exception cref="LuaParseException">If the parsing is unsuccessful</exception>
    public static async ValueTask<LuaClosure> LoadFileAsync(
        this LuaState state,
        string? fileName,
        string mode,
        LuaTable? environment,
        CancellationToken cancellationToken
    )
    {
        if (fileName is null)
        {
            var input = state.Platform.StandardIO.Input;
            if (input is StandardIOStream standardInput)
                input = standardInput.InnerStream;
            return await LoadStreamAsync(
                state,
                input,
                "=stdin",
                mode,
                environment,
                cancellationToken
            );
        }

        var name = state.Platform.EncodeText("@" + fileName);
        using var stream = await state.GlobalState.Platform.FileSystem.Open(
            fileName,
            LuaFileOpenMode.Read,
            cancellationToken
        );

        return await LoadStreamAsync(state, stream, name, mode, environment, cancellationToken);
    }

    static async ValueTask<LuaClosure> LoadStreamAsync(
        LuaState state,
        ILuaStream stream,
        string name,
        string mode,
        LuaTable? environment,
        CancellationToken cancellationToken
    )
    {
        LuaClosure closure;
        if (stream is ILuaByteStream byteStream)
        {
            var firstByte = await byteStream.ReadByteAsync(cancellationToken);
            if (firstByte is not ('\e' or '#' or 0xEF) && !mode.Contains('t'))
            {
                throw new Exception("attempt to load a text chunk (mode is 'b')");
            }

            if (firstByte < 0)
            {
                closure = state.LoadCore(ReadOnlySpan<byte>.Empty, name, mode, environment);
            }
            else
            {
                using var source = new ArrayPoolBufferWriter<byte>();
                source.GetSpan(1)[0] = (byte)firstByte;
                source.Advance(1);
                await byteStream.ReadBytesAsync(source, cancellationToken);
                var bytes = source.WrittenSpan;
                var chunk = BomUtility.SkipUtf8Bom(bytes);
                var text = bytes;
                if (!chunk.IsEmpty && chunk[0] == '#')
                {
                    var newline = chunk.IndexOf((byte)'\n');
                    text = newline < 0 ? default : chunk[newline..];
                    chunk = newline < 0 ? default : chunk[(newline + 1)..];
                }
                // Keep the comment's newline for text source line numbers.
                closure = state.LoadCore(
                    !chunk.IsEmpty && chunk[0] == '\e' ? chunk : text,
                    name,
                    mode,
                    environment
                );
            }
        }
        else if (!mode.Contains('t'))
        {
            throw new Exception("attempt to load a text chunk (mode is 'b')");
        }
        else
        {
            var source = await stream.ReadAllAsync(cancellationToken);
            var text = source.AsSpan();
            if (!text.IsEmpty && text[0] == '\uFEFF')
                text = text[1..];
            if (!text.IsEmpty && text[0] == '#')
            {
                var newline = text.IndexOf('\n');
                text = newline < 0 ? default : text[newline..];
            }
            closure = state.LoadCore(text, name, environment);
        }

        return closure;
    }

    /// <summary>Executes .NET source text with an optional .NET chunk name.</summary>
    public static ValueTask<int> DoStringAsync(
        this LuaState state,
        string source,
        Memory<LuaValue> results,
        string? chunkName = null,
        CancellationToken cancellationToken = default
    )
    {
        var closure = state.Load(source, chunkName ?? source);
        return ExecuteAsync(state, closure, results, cancellationToken);
    }

    /// <summary>Executes .NET source text with an optional .NET chunk name.</summary>
    public static ValueTask<LuaValue[]> DoStringAsync(
        this LuaState state,
        string source,
        string? chunkName = null,
        CancellationToken cancellationToken = default
    )
    {
        var closure = state.Load(source, chunkName ?? source);
        return ExecuteAsync(state, closure, cancellationToken);
    }

    public static ValueTask<int> ExecuteAsync(
        this LuaState state,
        ReadOnlySpan<byte> source,
        Memory<LuaValue> results,
        string chunkName,
        CancellationToken cancellationToken = default
    )
    {
        var closure = state.Load(source, chunkName);
        return ExecuteAsync(state, closure, results, cancellationToken);
    }

    public static ValueTask<LuaValue[]> ExecuteAsync(
        this LuaState state,
        ReadOnlySpan<byte> source,
        string chunkName,
        CancellationToken cancellationToken = default
    )
    {
        var closure = state.Load(source, chunkName);
        return ExecuteAsync(state, closure, cancellationToken);
    }

    /// <summary>Executes a file whose path is .NET text, including in byte-string mode.</summary>
    /// <exception cref="LuaCompileException">The script contains invalid semantics</exception>
    /// <exception cref="LuaParseException">If the parsing is unsuccessful</exception>
    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<int> DoFileAsync(
        this LuaState state,
        string path,
        Memory<LuaValue> buffer,
        CancellationToken cancellationToken = default
    )
    {
        var closure = await state.LoadFileAsync(path, "bt", null, cancellationToken);
        var count = await state.RunAsync(closure, 0, cancellationToken);
        using var results = state.ReadStack(count);
        results.AsSpan()[..Math.Min(buffer.Length, results.Length)].CopyTo(buffer.Span);
        return results.Count;
    }

    /// <summary>Executes a file whose path is .NET text, including in byte-string mode.</summary>
    /// <exception cref=""></exception>
    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<LuaValue[]> DoFileAsync(
        this LuaState state,
        string path,
        CancellationToken cancellationToken = default
    )
    {
        var closure = await state.LoadFileAsync(path, "bt", null, cancellationToken);
        var count = await state.RunAsync(closure, 0, cancellationToken);
        using var results = state.ReadStack(count);
        return results.AsSpan().ToArray();
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<int> ExecuteAsync(
        this LuaState state,
        LuaClosure closure,
        Memory<LuaValue> buffer,
        CancellationToken cancellationToken = default
    )
    {
        var count = await state.RunAsync(closure, 0, cancellationToken);
        using var results = state.ReadStack(count);
        results.AsSpan()[..Math.Min(buffer.Length, results.Length)].CopyTo(buffer.Span);
        return results.Count;
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<LuaValue[]> ExecuteAsync(
        this LuaState state,
        LuaClosure closure,
        CancellationToken cancellationToken = default
    )
    {
        var count = await state.RunAsync(closure, 0, cancellationToken);
        using var results = state.ReadStack(count);
        return results.AsSpan().ToArray();
    }

    public static void Push(this LuaState state, LuaValue value)
    {
        state.Stack.Push(value);
    }

    public static void Push(this LuaState state, params ReadOnlySpan<LuaValue> span)
    {
        state.Stack.PushRange(span);
    }

    public static void Pop(this LuaState state, int count)
    {
        state.Stack.Pop(count);
    }

    public static LuaValue Pop(this LuaState state)
    {
        return state.Stack.Pop();
    }

    public static LuaStackReader ReadStack(this LuaState state, int argumentCount)
    {
        var stack = state.Stack;
        return new(stack, stack.Count - argumentCount);
    }

    public static ValueTask<LuaValue> AddAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(numX + numY);
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Add,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> SubAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(numX - numY);
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Sub,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> MulAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(numX * numY);
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Mul,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> DivAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(numX / numY);
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Div,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> ModAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(LuaVirtualMachine.Mod(numX, numY));
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Mod,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> PowAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadDouble(out var numX) && y.TryReadDouble(out var numY))
        {
            return new(Math.Pow(numX, numY));
        }

        return LuaVirtualMachine.ExecuteBinaryOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Pow,
            cancellationToken
        );
    }

    public static ValueTask<LuaValue> UnmAsync(
        this LuaState state,
        LuaValue value,
        CancellationToken cancellationToken = default
    )
    {
        if (value.TryReadDouble(out var numB))
        {
            return new(-numB);
        }

        return LuaVirtualMachine.ExecuteUnaryOperationMetaMethod(
            state,
            value,
            OpCode.Unm,
            cancellationToken,
            isHostCall: true
        );
    }

    public static ValueTask<LuaValue> LenAsync(
        this LuaState state,
        LuaValue value,
        CancellationToken cancellationToken = default
    )
    {
        if (value.TryReadString(out var str))
        {
            return new(str.Length);
        }

        if (value.TryReadTable(out var table) && table.Metatable is null)
        {
            return new(table.ArrayLength);
        }

        return LuaVirtualMachine.ExecuteUnaryOperationMetaMethod(
            state,
            value,
            OpCode.Len,
            cancellationToken,
            isHostCall: true
        );
    }

    public static ValueTask<bool> LessThanAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    ) => LessThanCoreAsync(state, x, y, cancellationToken, isHostCall: true);

    internal static ValueTask<bool> LessThanCoreAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken,
        bool isHostCall = false
    )
    {
        if (x.TryReadNumber(out var numX) && y.TryReadNumber(out var numY))
        {
            return new(numX < numY);
        }

        if (x.TryReadString(out var strX) && y.TryReadString(out var strY))
        {
            var c = StringComparer.Ordinal.Compare(strX, strY);
            return new(c < 0);
        }

        return LuaVirtualMachine.ExecuteCompareOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Lt,
            cancellationToken,
            isHostCall
        );
    }

    public static ValueTask<bool> LessThanOrEqualsAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x.TryReadNumber(out var numX) && y.TryReadNumber(out var numY))
        {
            return new(numX <= numY);
        }

        if (x.TryReadString(out var strX) && y.TryReadString(out var strY))
        {
            var c = StringComparer.Ordinal.Compare(strX, strY);
            return new(c <= 0);
        }

        return LuaVirtualMachine.ExecuteCompareOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Le,
            cancellationToken,
            isHostCall: true
        );
    }

    public static ValueTask<bool> EqualsAsync(
        this LuaState state,
        LuaValue x,
        LuaValue y,
        CancellationToken cancellationToken = default
    )
    {
        if (x == y)
        {
            return new(true);
        }

        return LuaVirtualMachine.ExecuteCompareOperationMetaMethod(
            state,
            x,
            y,
            OpCode.Eq,
            cancellationToken,
            isHostCall: true
        );
    }

    [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
    public static async ValueTask<LuaValue> GetTableAsync(
        this LuaState state,
        LuaValue table,
        LuaValue key,
        CancellationToken cancellationToken = default
    )
    {
        if (table.TryReadTable(out var luaTable))
        {
            if (luaTable.TryGetValue(key, out var value))
            {
                return value;
            }
        }

        return await LuaVirtualMachine.ExecuteGetTableSlowPath(
            state,
            table,
            key,
            cancellationToken,
            isHostCall: true
        );
    }

    public static ValueTask SetTableAsync(
        this LuaState state,
        LuaValue table,
        LuaValue key,
        LuaValue value,
        CancellationToken cancellationToken = default
    ) => SetTableCoreAsync(state, table, key, value, cancellationToken, isHostCall: true);

    internal static ValueTask SetTableCoreAsync(
        this LuaState state,
        LuaValue table,
        LuaValue key,
        LuaValue value,
        CancellationToken cancellationToken,
        bool isHostCall = false
    )
    {
        if (key.TryReadNumber(out var numB))
        {
            if (double.IsNaN(numB))
            {
                throw new LuaRuntimeException(state, "table index is NaN");
            }
        }

        if (table.TryReadTable(out var luaTable))
        {
            ref var valueRef = ref luaTable.FindValueForWrite(key);
            if (!Unsafe.IsNullRef(ref valueRef) && valueRef.Type != LuaValueType.Nil)
            {
                luaTable.SetExistingValue(key, ref valueRef, value);
                return default;
            }
        }

        return LuaVirtualMachine.ExecuteSetTableSlowPath(
            state,
            table,
            key,
            value,
            cancellationToken,
            isHostCall
        );
    }

    public static ValueTask<LuaValue> ConcatAsync(
        this LuaState state,
        ReadOnlySpan<LuaValue> values,
        CancellationToken cancellationToken = default
    )
    {
        state.Stack.PushRange(values);
        return ConcatAsync(state, values.Length, cancellationToken);
    }

    public static ValueTask<LuaValue> ConcatAsync(
        this LuaState state,
        int concatCount,
        CancellationToken cancellationToken = default
    )
    {
        return LuaVirtualMachine.Concat(state, concatCount, cancellationToken);
    }

    public static ValueTask<int> CallAsync(
        this LuaState state,
        int funcIndex,
        CancellationToken cancellationToken = default
    )
    {
        return state.CallAsync(funcIndex, funcIndex, cancellationToken);
    }

    public static ValueTask<int> CallAsync(
        this LuaState state,
        int funcIndex,
        int returnBase,
        CancellationToken cancellationToken = default
    )
    {
        if (state.ErrorHandlerIndex == 0)
            return LuaVirtualMachine.Call(state, funcIndex, returnBase, cancellationToken);
        return Impl(state, funcIndex, returnBase, cancellationToken);

        [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<int> Impl(
            LuaState state,
            int funcIndex,
            int returnBase,
            CancellationToken cancellationToken
        )
        {
            // Host callers can catch the error before it propagates back into Lua.
            var previousHandler = state.ErrorHandlerIndex;
            state.ErrorHandlerIndex = 0;
            try
            {
                return await LuaVirtualMachine.Call(
                    state,
                    funcIndex,
                    returnBase,
                    cancellationToken
                );
            }
            finally
            {
                state.ErrorHandlerIndex = previousHandler;
            }
        }
    }

    public static ValueTask<LuaValue[]> CallAsync(
        this LuaState state,
        LuaValue function,
        ReadOnlySpan<LuaValue> arguments,
        CancellationToken cancellationToken = default
    )
    {
        var funcIndex = state.Stack.Count;
        state.Stack.PushRange(function, arguments);
        return Impl(state, funcIndex, cancellationToken);

        [AsyncMethodBuilder(typeof(LightAsyncValueTaskMethodBuilder<>))]
        static async ValueTask<LuaValue[]> Impl(
            LuaState state,
            int funcIndex,
            CancellationToken cancellationToken
        )
        {
            var previousHandler = state.ErrorHandlerIndex;
            state.ErrorHandlerIndex = 0;
            try
            {
                await LuaVirtualMachine.Call(state, funcIndex, funcIndex, cancellationToken);
                return state.Stack.AsSpan()[funcIndex..].ToArray();
            }
            finally
            {
                state.ErrorHandlerIndex = previousHandler;
                state.Stack.PopUntil(funcIndex);
            }
        }
    }
}
