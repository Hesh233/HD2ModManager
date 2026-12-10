// Test-only compile shim. VpkOfflineBlinkOptions.cs is linked from the manager project so
// VpkModelDecision can be compiled in this Core-only test assembly; its StudioInput property
// mentions a manager UI/DTO type that these tests never construct. Linking the real DTO would
// pull in the whole WPF import pipeline, so provide the empty type name here instead.
namespace HD2ModManager.Services;

internal sealed record StudioOfflineBlinkInput;
