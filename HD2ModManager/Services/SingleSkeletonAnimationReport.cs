using System.IO;
using System.Linq;
using System.Text.Json;

namespace HD2ModManager.Services;

/// <summary>Commit only the control-safe standalone single processor with real IK diagnostics.</summary>
internal static class SingleSkeletonAnimationReport
{
    private sealed record PlaybackContract(string Revision, string SourceSha256, string BundleSha256, int Clips, int Bones);

    private static readonly PlaybackContract NormalR2 = new("normal-reference-r2",
        "4030765f8066141df8ecd0440322d128a4827d2cf9f5064a3a918b34eaefbf18",
        "5df2f22b11bba8b30ffa4a231c6c56949ada67b66d56b429482e260e052ddc5a", 3180, 90);

    // This tuple identifies the installed 2026-12-08 playback bundle, not just a clip count.
    private static readonly PlaybackContract NormalR3 = new("normal-reference-r3-20261208",
        "dd36fd0305cb937603863d79e9ba43073fad75005bb4ed33f85a4900f65dfee0",
        "42098c31e53f919132393066fb98f0e59087936cc4fa7f120817f3fb930eab91", 3353, 91);

    internal static void Validate(string json, bool allowSample = false)
    {
        using var document = JsonDocument.Parse(json);
        Validate(document.RootElement, allowSample);
    }

    // Return the authenticated full clip count for the independent-resource gate.
    internal static int Validate(JsonElement root, bool allowSample = false)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("单骨架动画构建报告不是 JSON 对象。");
        bool Text(string name,string value) => root.TryGetProperty(name,out var item) && item.ValueKind==JsonValueKind.String && item.GetString()==value;
        bool Flag(string name,bool value) => root.TryGetProperty(name,out var item) && item.ValueKind==(value?JsonValueKind.True:JsonValueKind.False);
        bool Number(string name,out int value)
        {value=0;return root.TryGetProperty(name,out var item) && item.ValueKind==JsonValueKind.Number && item.TryGetInt32(out value);}
        var contract = Text("playbackRevision", NormalR2.Revision) ? NormalR2
            : Text("playbackRevision", NormalR3.Revision) ? NormalR3 : null;
        if (contract is null || !Text("referencePlaybackSha256", contract.SourceSha256)
            || !Text("referencePlaybackBundleSha256", contract.BundleSha256)
            || !Number("referencePlaybackClips", out var templates) || templates != contract.Clips)
            throw new InvalidDataException("单骨架动画的正常播放模板不匹配：仅支持完整的 R2 或 R3 版本、SHA 与条数组合。");

        var built=root.TryGetProperty("animations",out var animations) && animations.ValueKind==JsonValueKind.Array?animations.GetArrayLength():-1;
        var sampleOnly=root.TryGetProperty("sampleOnly",out var sample) && sample.ValueKind==JsonValueKind.True;
        var fingerSafe=Text("pipelineVersion","1.0.22");
        var optimized=Text("pipelineVersion","1.0.21") || fingerSafe;
        var legacy=Text("pipelineVersion","1.0.20") && !root.TryGetProperty("outputEncodingProfile",out _);
        var valid=Text("status","complete") && (legacy || optimized)
            && (contract != NormalR3 || (fingerSafe && Number("channelCount", out var channels) && channels == contract.Bones))
            && (!fingerSafe || Text("fingerSegmentPolicy","native-axis-source-length-finger-chain-v1")) && Text("skeleton","hd2")
            && Text("processor","anim_batch_mod.batch.build_batch_entries") && Text("processingProfile","standard-single-v3-normal-reference")
            && Text("frameTimePolicy","user-normal-pack-template")
            && Flag("preservePlaybackTiming",false) && Flag("preserveReferencePlayback",true)
            && Text("controlMarkerPolicy","original-hd2-local-v1") && Flag("preserveUnmodifiedChannels",false)
            && Flag("sourceRigRetained",false) && Flag("attachmentLua",false) && Flag("attachmentSwap",false)
            && Flag("preserveHandBendFrame",false) && Flag("preserveSourceKeyTimes",false) && Flag("preserveUnchangedBytes",true)
            && Number("boneCount",out var bones) && bones==contract.Bones
            && Number("expected_animations",out var expected) && expected>0 && expected==built
            && Number("available_animations",out var available) && available==contract.Clips && available>=expected
            && (allowSample || (!sampleOnly && available==expected)) && (available==expected || sampleOnly)
            && root.TryGetProperty("ikChains",out var chainDocument) && chainDocument.ValueKind==JsonValueKind.Object;
        // The accepted size pass is output-only: the R2 reference/IK contract
        // remains authoritative. Never accept a test profile or unverified sparse output.
        if (optimized)
        {
            valid &= Text("outputEncodingProfile","single-constant-float-boundary2-v1")
                && Flag("preserveDenseFrames",false) && Flag("preserveRetainedKeyBytes",true)
                && Flag("preserveOriginalScaleRecords",true) && Flag("additiveBytePassthrough",true)
                && Text("constantTrackEquality","serialized-exact-no-epsilon-no-quaternion-sign-folding")
                && Number("boundaryFramesEachEnd",out var boundary) && boundary==2;
            if (!root.TryGetProperty("animationCompaction",out var compaction) || compaction.ValueKind!=JsonValueKind.Object)
                valid=false;
            else
            {
                bool Count(string key,out long value)
                {value=0;return compaction.TryGetProperty(key,out var item) && item.ValueKind==JsonValueKind.Number && item.TryGetInt64(out value);}
                valid &= compaction.TryGetProperty("profile",out var profile) && profile.ValueKind==JsonValueKind.String
                    && profile.GetString()=="single-constant-float-boundary2-v1"
                    && compaction.TryGetProperty("verified",out var verified) && verified.ValueKind==JsonValueKind.True
                    && Count("clips",out var clips) && clips==built
                    && Count("normalClips",out var normal) && normal>=0 && normal<=built
                    && Count("additiveClips",out var additive) && additive>=0 && additive<=built && normal+additive==built
                    && Count("boundaryFramesEachEnd",out var frames) && frames==2
                    && Count("originalBytes",out var original) && original>0
                    && Count("outputBytes",out var output) && output>0 && output<=original
                    && Count("removedBytes",out var removed) && removed==original-output
                    && Count("removedKeysOneBlock",out var keys) && keys>=0;
            }
        }
        var targets=new[]{"l_hand","r_hand","l_foot","r_foot"};
        if(valid)
        {
            var chains=root.GetProperty("ikChains");
            foreach(var target in targets)
            {
                if(!chains.TryGetProperty(target,out var row) || row.ValueKind!=JsonValueKind.Object
                    || !row.TryGetProperty("chain",out var chain) || chain.ValueKind!=JsonValueKind.Array || chain.GetArrayLength()!=2
                    || chain.EnumerateArray().Any(x=>x.ValueKind!=JsonValueKind.String)
                    || !row.TryGetProperty("target_multiplier",out var multiplier) || multiplier.ValueKind!=JsonValueKind.Array || multiplier.GetArrayLength()!=3
                    || multiplier.EnumerateArray().Any(x=>x.ValueKind!=JsonValueKind.Number || !x.TryGetDouble(out var n) || !double.IsFinite(n)))
                {valid=false;break;}
            }
        }
        var ikEnabled=false;
        if(!root.TryGetProperty("options",out var options) || options.ValueKind!=JsonValueKind.Object
            || !options.TryGetProperty("ik_correction",out var ik) || ik.ValueKind is not (JsonValueKind.True or JsonValueKind.False))valid=false;
        else ikEnabled=ik.GetBoolean();
        if (options.ValueKind == JsonValueKind.Object)
        {
            if (!options.TryGetProperty("source_arm_constraints", out var sourceArm)
                || sourceArm.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !Text("armTargetPolicy", sourceArm.ValueKind == JsonValueKind.True
                    ? "source-angle-standard-ray-v1" : "legacy-world")) valid = false;
        }
        if (!Number("armTargetProjections", out var projections) || projections < 0
            || !root.TryGetProperty("armRequestedTargetMaxDistance", out var displacement)
            || displacement.ValueKind != JsonValueKind.Number || !displacement.TryGetDouble(out var deviation) || !double.IsFinite(deviation) || deviation < 0) valid = false;
        if(!Number("ikEvaluations",out var evaluations) || evaluations<0 || (ikEnabled && evaluations==0))valid=false;
        if (!valid)
            throw new InvalidDataException($"单骨架动画未通过 {contract.Revision} 契约：检查骨骼通道、动画完整性、原生手指轴、手脚 IK 及字节保留/播放边界。");
        return contract.Clips;
    }
}
