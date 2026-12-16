using Lua.Standard;

namespace Lua.Tests;

public class LoopTests
{
    [Test]
    public async Task Test_NumericFor()
    {
        var source =
            @"
local n = 0
for i = 1, 10 do
    n = n + i
end
return n";
        var result = await LuaState.Create().DoStringAsync(source);

        Assert.That(result, Has.Length.EqualTo(1));
        Assert.That(result[0], Is.EqualTo(new LuaValue(55)));
    }

    [Test]
    public async Task Test_NumericFor_WithStep()
    {
        var source =
            @"
local n = 0
for i = 0, 10, 2 do
    n = n + i
end
return n";
        var result = await LuaState.Create().DoStringAsync(source);

        Assert.That(result, Has.Length.EqualTo(1));
        Assert.That(result[0], Is.EqualTo(new LuaValue(30)));
    }

    [Test]
    public async Task Test_While()
    {
        var source =
            @"
local n = 0
while n < 100 do
    n = n + 1
end
return n";
        var result = await LuaState.Create().DoStringAsync(source);

        Assert.That(result, Has.Length.EqualTo(1));
        Assert.That(result[0], Is.EqualTo(new LuaValue(100)));
    }

    [Test]
    public async Task Test_NumericFor_MetamethodResultDoesNotCorruptLoopState()
    {
        var source =
            @"
local mt = {}
mt.__add = function(a, b) return setmetatable({ v = a.v + b.v }, mt) end
local acc = setmetatable({ v = 0 }, mt)
for i = 1, 5 do
    acc = acc + setmetatable({ v = i }, mt)
end
return acc.v";

        var state = LuaState.Create();
        state.OpenStandardLibraries();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await state.DoStringAsync(source, "@test.lua", cts.Token);

        Assert.That(result, Has.Length.EqualTo(1));
        Assert.That(result[0], Is.EqualTo(new LuaValue(15)));
    }

    [Test]
    public async Task Test_NumericFor_IndexMetamethodResultDoesNotCorruptLoopState()
    {
        var source =
            @"
local proxy = setmetatable({}, { __index = function(_, k) return k end })
local sum = 0
for i = 1, 5 do
    sum = sum + proxy[i]
end
return sum";

        var state = LuaState.Create();
        state.OpenStandardLibraries();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await state.DoStringAsync(source, "@test.lua", cts.Token);

        Assert.That(result, Has.Length.EqualTo(1));
        Assert.That(result[0], Is.EqualTo(new LuaValue(15)));
    }

    [TestCase("next, {10, 20}, nil, 'extra'")]
    [TestCase("next, {10, 20}, nil, 'extra', 'more'")]
    [TestCase("next, {10, 20}, nil, tostring(1)")]
    [TestCase("next, {10, 20}, nil, ...")]
    public async Task Test_GenericFor_ExtraExpressionsAreDiscarded(string expressions)
    {
        var source =
            $@"
local r = {{}}
for k, v in {expressions} do
    do
        local a = k
        r[#r + 1] = a + v
    end
end
for k, v in {expressions} do
    local a = k
    r[#r + 1] = a + v
end
return table.concat(r, ',')";

        var state = LuaState.Create();
        state.OpenStandardLibraries();
        var result = await state.DoStringAsync(source);

        Assert.That(result, Has.Length.EqualTo(1));
        Assert.That(result[0], Is.EqualTo(new LuaValue("11,22,11,22")));
    }
}
