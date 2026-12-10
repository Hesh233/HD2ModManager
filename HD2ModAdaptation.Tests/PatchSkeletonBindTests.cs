using System.Numerics;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModAdaptation.PatchReconstruction.UnitMesh.SingleSkeleton;
using Xunit;

namespace HD2ModAdaptation.Tests;

public sealed class PatchSkeletonBindTests
{
    private static readonly string[] Names=["boss","hips","chest","head","l_shoulder","r_shoulder","l_elbow","r_elbow",
        "l_hand","r_hand","l_thigh","r_thigh","l_knee","r_knee","l_foot","r_foot","attach_hand_l"];
    private static (UnitTransformInfo Rig,UnitBoneNames Names) Fixture()
    {
        var locals=Names.Select((name,i)=>new UnitLocalTransform([1,0,0,0,1,0,0,0,1],
            i==0 ? [0,0,1] : i==4 ? [-1,0,0] : [0,1,0],[1,1,1],0)).ToArray();
        var hashes=Enumerable.Range(1,Names.Length).Select(i=>(uint)i).ToArray();
        var info=new UnitTransformInfo(0,0,0,locals,[],Enumerable.Range(0,Names.Length).Select(i=>new UnitTransformEntry(i==0 ? (ushort)0 : (ushort)1,0)).ToArray(),hashes);
        return (info with{Matrices=PatchSkeletonBind.WorldTransforms(info).Select(m=>new UnitTransformMatrix(PatchSkeletonBind.Values(m))).ToArray()},new(hashes,Names));
    }
    [Theory][InlineData(0)][InlineData(-1)][InlineData(10.1)][InlineData(double.NaN)][InlineData(double.PositiveInfinity)]
    public void RejectsInvalidModelScale(double scale)
    { var f=Fixture();Assert.Throws<ArgumentOutOfRangeException>(()=>PatchSkeletonBind.Create(f.Rig,f.Names,f.Rig,scale)); }

    [Fact] public void NativePoseAndScaleOneAreIdentityWithinFloatTolerance()
    {
        var f=Fixture();var b=PatchSkeletonBind.Create(f.Rig,f.Names,f.Rig,1);
        Assert.All(b.Transforms.Matrices.Zip(f.Rig.Matrices),p=>Assert.All(p.First.Values.Zip(p.Second.Values),v=>Assert.InRange(Math.Abs(v.First-v.Second),0,1e-6f)));
    }
    [Fact] public void SourceLengthUsesNativeDirectionAndExactRequestedScale()
    {
        var f=Fixture();var locals=f.Rig.LocalTransforms.ToArray();locals[4]=locals[4] with{Position=[0,2,0]};
        var source=f.Rig with{LocalTransforms=locals};var b=PatchSkeletonBind.Create(f.Rig,f.Names,source,1.07);
        var p=b.Transforms.LocalTransforms[4].Position;
        Assert.InRange(p[0],-2.14001f,-2.13999f);Assert.Equal(0,p[1]);Assert.Equal(0,p[2]);
    }
    [Fact] public void NativeControlLocalIsNotScaledOrReplacedBySource()
    {
        var f=Fixture();var locals=f.Rig.LocalTransforms.ToArray();locals[^1]=locals[^1] with{Position=[99,88,77]};
        var b=PatchSkeletonBind.Create(f.Rig,f.Names,f.Rig with{LocalTransforms=locals},2);
        Assert.Equal(f.Rig.LocalTransforms[^1],b.Transforms.LocalTransforms[^1]);
        Assert.Equal(2,b.Transforms.LocalTransforms[0].Position[2]);
    }
    [Fact] public void PerUnitExtraBonesAndParentsAreRetainedByHash()
    {
        var f=Fixture();var source=f.Rig with{ NameHashes=f.Rig.NameHashes.Concat(new uint[]{900,901}).ToArray(),
            LocalTransforms=f.Rig.LocalTransforms.Concat(new[]{f.Rig.LocalTransforms[1],f.Rig.LocalTransforms[2]}).ToArray(),
            Entries=f.Rig.Entries.Concat(new[]{new UnitTransformEntry(1,18),new UnitTransformEntry(1,8)}).ToArray() };
        var target=PatchSkeletonBind.Create(f.Rig,f.Names,f.Rig,1).ForUnit(source);
        Assert.Equal(900u,target.NameHashes[17]);Assert.Equal((ushort)18,target.Entries[17].ParentIndex);
        Assert.Equal(901u,target.NameHashes[18]);Assert.Equal((ushort)8,target.Entries[18].ParentIndex);
        Assert.Equal(source.LocalTransforms[17],target.LocalTransforms[17]);Assert.Equal(source.LocalTransforms[18],target.LocalTransforms[18]);
    }
    [Fact] public void DistinctWholeBodyBindsCannotShareAnimationCalibration()
    {
        var f=Fixture();var locals=f.Rig.LocalTransforms.ToArray();locals[4]=locals[4] with{Position=[-1.01f,0,0]};
        var b=PatchSkeletonBind.Create(f.Rig,f.Names,f.Rig,1);
        Assert.Throws<InvalidDataException>(()=>b.ValidateSharedSource(f.Rig,f.Rig with{LocalTransforms=locals}));
    }
    [Fact] public void MissingHeadFailsInsteadOfHugeHeightScaling()
    {
        var f=Fixture();var source=f.Rig with{NameHashes=f.Rig.NameHashes.Select(h=>h==4?404u:h).ToArray()};
        Assert.Throws<InvalidDataException>(()=>PatchSkeletonBind.Create(f.Rig,f.Names,source,1));
    }
    [Fact] public void CyclicGraphIsRejected()
    {
        var f=Fixture();var entries=f.Rig.Entries.ToArray();entries[0]=new(0,1);
        Assert.Throws<InvalidDataException>(()=>PatchSkeletonBind.WorldTransforms(f.Rig with{Entries=entries}));
    }
    [Fact] public void OutOfRangeParentIsRejected()
    {
        var f=Fixture();var entries=f.Rig.Entries.ToArray();entries[1]=new(1,200);
        Assert.Throws<InvalidDataException>(()=>PatchSkeletonBind.WorldTransforms(f.Rig with{Entries=entries}));
    }
    [Fact] public void DuplicateHashesAreRejected()
    { var f=Fixture();Assert.Throws<InvalidDataException>(()=>PatchSkeletonBind.WorldTransforms(f.Rig with{NameHashes=Enumerable.Repeat(1u,Names.Length).ToArray()})); }
    [Fact] public void NonFiniteLocalIsRejected()
    {
        var f=Fixture();var locals=f.Rig.LocalTransforms.ToArray();locals[2]=locals[2] with{Position=[float.NaN,0,0]};
        Assert.Throws<InvalidDataException>(()=>PatchSkeletonBind.WorldTransforms(f.Rig with{LocalTransforms=locals}));
    }
    [Theory][InlineData(0)][InlineData(-1)][InlineData(10.1)][InlineData(double.NaN)][InlineData(double.PositiveInfinity)]
    public void UniformRootScaleRejectsInvalidModelScale(double scale)
    { var f=Fixture();Assert.Throws<ArgumentOutOfRangeException>(()=>PatchSkeletonBind.CreateUniformRootScaled(f.Rig,f.Names,f.Rig,scale)); }

    [Fact] public void UniformRootScaleOneIsIdentity()
    {
        var f=Fixture();var b=PatchSkeletonBind.CreateUniformRootScaled(f.Rig,f.Names,f.Rig,1);
        Assert.All(b.Transforms.Matrices.Zip(f.Rig.Matrices),p=>Assert.All(p.First.Values.Zip(p.Second.Values),v=>Assert.InRange(Math.Abs(v.First-v.Second),0,1e-5f)));
    }

    [Fact] public void UniformRootScaleScalesEveryBoneIncludingControlBones()
    {
        const float s=0.5f;var f=Fixture();
        var baseBind=PatchSkeletonBind.CreateUniformRootScaled(f.Rig,f.Names,f.Rig,1);
        var scaled=PatchSkeletonBind.CreateUniformRootScaled(f.Rig,f.Names,f.Rig,s);
        // Ground = lowest body-bone world Z at scale 1. In the fixture every body bone sits at Z=1.
        var ground=1f;var dz=ground*(1f-s);
        Assert.Equal(f.Rig.NameHashes.Count,scaled.Transforms.Matrices.Count);
        for(var i=0;i<f.Rig.NameHashes.Count;i++)
        {
            var b=baseBind.Transforms.Matrices[i].Values;var v=scaled.Transforms.Matrices[i].Values;
            // Linear part of every bone (body AND control) is scaled by s (children inherit).
            Assert.InRange(v[0],b[0]*s-1e-5f,b[0]*s+1e-5f);
            Assert.InRange(v[5],b[5]*s-1e-5f,b[5]*s+1e-5f);
            Assert.InRange(v[10],b[10]*s-1e-5f,b[10]*s+1e-5f);
            // Translation = origin-scaled base translation, plus the shared ground offset on Z.
            Assert.InRange(v[12],b[12]*s-1e-5f,b[12]*s+1e-5f);
            Assert.InRange(v[13],b[13]*s-1e-5f,b[13]*s+1e-5f);
            Assert.InRange(v[14],b[14]*s+dz-1e-5f,b[14]*s+dz+1e-5f);
        }
        // The attach (control, non-body) bone must be scaled too — this is what the old body-only path missed.
        var attach=f.Rig.NameHashes.Count-1;
        Assert.InRange(scaled.Transforms.Matrices[attach].Values[0],s-1e-5f,s+1e-5f);
    }

    [Fact] public void UniformRootScalePreservesGroundContact()
    {
        var f=Fixture();var b1=PatchSkeletonBind.CreateUniformRootScaled(f.Rig,f.Names,f.Rig,1);
        var before=b1.Transforms.Matrices;
        foreach(var scale in new[]{0.6,0.75,0.92,1.3,2.0})
        {
            var b=PatchSkeletonBind.CreateUniformRootScaled(f.Rig,f.Names,f.Rig,scale);
            var lowBefore=Enumerable.Range(0,f.Rig.NameHashes.Count).Where(i=>b.BodyHashes.Contains(f.Rig.NameHashes[i])).Min(i=>before[i].Values[14]);
            var lowAfter=Enumerable.Range(0,f.Rig.NameHashes.Count).Where(i=>b.BodyHashes.Contains(f.Rig.NameHashes[i])).Min(i=>b.Transforms.Matrices[i].Values[14]);
            Assert.InRange(lowAfter,lowBefore-2e-5f,lowBefore+2e-5f);
        }
    }

    [Fact] public void MeshlessReferenceHeaderIsSupportedAndBoundsAreGuarded()
    {
        var f=Fixture();var bytes=new byte[96+16+Names.Length*136];BitConverter.GetBytes(96u).CopyTo(bytes,52);
        using(var w=new BinaryWriter(new MemoryStream(bytes,true)))
        {
            w.BaseStream.Position=96;w.Write((uint)Names.Length);w.Write(0);w.Write(0);w.Write(0);
            foreach(var local in f.Rig.LocalTransforms)foreach(var v in local.Rotation.Concat(local.Position).Concat(local.Scale).Append(local.Padding))w.Write(v);
            foreach(var matrix in f.Rig.Matrices)foreach(var v in matrix.Values)w.Write(v);
            foreach(var entry in f.Rig.Entries){w.Write(entry.Increment);w.Write(entry.ParentIndex);}foreach(var h in f.Rig.NameHashes)w.Write(h);
        }
        var read=PatchSkeletonBind.ReadTransformInfo(bytes);Assert.Equal(f.Rig.NameHashes,read.NameHashes);
        BitConverter.GetBytes(uint.MaxValue).CopyTo(bytes,96);Assert.Throws<InvalidDataException>(()=>PatchSkeletonBind.ReadTransformInfo(bytes));
    }
}
