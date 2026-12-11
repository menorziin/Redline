using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Redline.Native;
using Redline.Shared;
using Xunit;
using static Redline.Native.RedlineNative;

namespace Redline.Tests;

public class InteropTests
{
    [Fact]
    public void ApiVersionMatches()
    {
        Assert.Equal(RedlineNative.ApiVersion, rl_api_version());
    }

    // Every RL_E_* constant mirrored in C# must name the same code in the core.
    [Fact]
    public void StatusCodesMatchNative()
    {
        var constants = typeof(RedlineNative).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name.StartsWith("RL_"));
        foreach (var field in constants)
        {
            int code = (int)field.GetRawConstantValue()!;
            string? nativeName = Marshal.PtrToStringUTF8(rl_status_name(code));
            Assert.Equal(field.Name, nativeName);
        }
    }

    [Theory]
    [InlineData(StructId.Range, typeof(RedlineNative.Range))]
    [InlineData(StructId.Metrics, typeof(Metrics))]
    [InlineData(StructId.FanPoint, typeof(FanPoint))]
    [InlineData(StructId.GfxInfo, typeof(GfxInfo))]
    [InlineData(StructId.DisplayInfo, typeof(DisplayInfo))]
    [InlineData(StructId.VramInfo, typeof(VramInfo))]
    public void StructLayoutMatchesNative(StructId id, Type type)
    {
        Assert.Equal(RL_OK, rl_struct_layout(id, out int nativeSize, out uint nativeHash));
        Assert.Equal(nativeSize, Marshal.SizeOf(type));
        Assert.Equal(nativeHash, OffsetHash(type));
    }

    // Same FNV-1a over field offsets, in declaration order, as the core.
    private static uint OffsetHash(Type type)
    {
        uint h = 2166136261u;
        var fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .OrderBy(f => f.MetadataToken);
        foreach (var f in fields)
        {
            h ^= (uint)Marshal.OffsetOf(type, f.Name).ToInt64();
            h *= 16777619u;
        }
        return h;
    }

    [Fact]
    public void ProfileWrittenByTheAppIsAcceptedByTheCore()
    {
        var profile = new Profile
        {
            Gpu = 0,
            ApplyOnStartup = false,
            Tuning = new TuningSection
            {
                PowerLimit = -10,
                Gfx = new GfxSection { MaxMhz = 100, VoltageMv = -40 },
                Fan = new FanSection
                {
                    ZeroRpm = false,
                    Curve = [new() { Temp = 40, Speed = 30 }, new() { Temp = 85, Speed = 100 }],
                },
            },
        };
        AssertValid(profile);
    }

    [Fact]
    public void PresetAndEmptyProfilesAreAccepted()
    {
        AssertValid(new Profile { Tuning = new TuningSection { Preset = "quiet" } });
        AssertValid(new Profile());
    }

    [Fact]
    public void BrokenProfileIsRejected()
    {
        string path = TempFile("{\"tuning\": {\"preset\": \"ludicrous\"}}");
        Assert.NotEqual(RL_OK, rl_profile_validate(path));
    }

    private static void AssertValid(Profile profile)
    {
        string path = TempFile(JsonSerializer.Serialize(profile, ProfileJsonContext.Default.Profile));
        Assert.Equal(RL_OK, rl_profile_validate(path));
    }

    private static string TempFile(string content)
    {
        string path = Path.Combine(Path.GetTempPath(), $"redline-test-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, content);
        return path;
    }
}
