using LogicAnalyzer.Core.Devices;

namespace LogicAnalyzer.Tests;

public class DevModeTests
{
    [Theory]
    [InlineData("""{"dev":1,"stage":6,"loops":559}""", 1)]
    [InlineData("""{"ok":true,"dev":0}""", 0)]
    [InlineData("""{"ok":true}""", -1)]
    [InlineData("kein json", -1)]
    [InlineData(null, -1)]
    public void Zustand_des_Entwicklermodus_wird_gelesen(string? reply, int expected) =>
        Assert.Equal(expected, DeviceCommands.DevState(reply));
}
