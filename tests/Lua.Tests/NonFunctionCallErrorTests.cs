using Lua.Standard;

namespace Lua.Tests;

/// <summary>
/// Calling a value that is not a function and has no callable <c>__call</c> must report the type
/// of the called value, whichever instruction or library function makes the call.
/// </summary>
public class NonFunctionCallErrorTests
{
    [TestCase("return (1)()", "number")]
    [TestCase("local t = {} return t()", "table")]
    [TestCase("return setmetatable({}, {__call = 1})()", "table")]
    [TestCase("for k in 5 do end", "number")]
    [TestCase("for k in setmetatable({}, {__call = 1}) do end", "table")]
    [TestCase("return setmetatable({}, {__add = 1}) + 1", "number")]
    [TestCase("return -setmetatable({}, {__unm = 'x'})", "string")]
    [TestCase("local t = setmetatable({}, {__lt = true}) return t < t", "boolean")]
    public void ReportsTheTypeOfTheCalledValue(string source, string type)
    {
        using var state = LuaState.Create();
        state.OpenStandardLibraries();
        var exception = Assert.ThrowsAsync<LuaRuntimeException>(async () =>
            await state.DoStringAsync(source, "=call")
        );
        Assert.That(
            exception!.Message,
            Is.EqualTo($"Lua-CSharp: call:1: attempt to call a {type} value")
        );
    }

    [TestCase("1", "number")]
    [TestCase("{}", "table")]
    [TestCase("setmetatable({}, {__call = 1})", "table")]
    public async Task ProtectedCallReportsTheTypeOfTheCalledValue(string value, string type)
    {
        using var state = LuaState.Create();
        state.OpenStandardLibraries();
        var results = await state.DoStringAsync($"return pcall({value})", "=call");
        Assert.That(results[0].Read<bool>(), Is.False);
        Assert.That(results[1].ToString(), Does.EndWith($"attempt to call a {type} value"));
    }
}
