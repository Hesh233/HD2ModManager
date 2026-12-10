using HD2ModAdaptation.Analysis;
using HD2ModCore.Domain;
using Xunit;
namespace HD2ModCli.Tests;
public sealed class PatchSkeletonRekeyBodyTests
{
    [Fact] public void OriginalSlimAndStockyGeometryUseMatchingBodyNotFirstSource()
    {
        var slim=Part(1,UnitMeshBodyVariant.Slim);var stocky=Part(2,UnitMeshBodyVariant.Stocky);
        Assert.Same(slim,CliVpkRekey.MatchSourceBody([slim,stocky],Part(11,UnitMeshBodyVariant.Slim)));
        Assert.Same(stocky,CliVpkRekey.MatchSourceBody([slim,stocky],Part(12,UnitMeshBodyVariant.Stocky)));
    }
    [Fact] public void ExistingAnyVpkSourceStillServesAllTargetBodies()
    {
        var any=Part(1,UnitMeshBodyVariant.Any);
        foreach(var body in new[]{UnitMeshBodyVariant.Slim,UnitMeshBodyVariant.Stocky,UnitMeshBodyVariant.Any})
            Assert.Same(any,CliVpkRekey.MatchSourceBody([any],Part(10,body)));
    }
    [Fact] public void ExactBodyWinsOverAnyFallback()
    {
        var any=Part(1,UnitMeshBodyVariant.Any);var exact=Part(2,UnitMeshBodyVariant.Stocky);
        Assert.Same(exact,CliVpkRekey.MatchSourceBody([any,exact],Part(10,UnitMeshBodyVariant.Stocky)));
    }
    [Fact] public void DistinctVariantsCannotBeArbitrarilyCollapsedIntoAny()
        =>Assert.Null(CliVpkRekey.MatchSourceBody([Part(1,UnitMeshBodyVariant.Slim),Part(2,UnitMeshBodyVariant.Stocky)],Part(10,UnitMeshBodyVariant.Any)));
    [Fact] public void InterchangeableVariantsServeAnAnyTargetCell()
    {
        // TG-8 arm cells are Any-only while the Patch source is split into Stocky/Slim copies of
        // the same sections. Dropping both made the arms invisible; pick deterministically (Slim first).
        var slim=Part(1,UnitMeshBodyVariant.Slim,"29e947414e07032f-2264");
        var stocky=Part(2,UnitMeshBodyVariant.Stocky,"29e947414e07032f-2264");
        Assert.Same(slim,CliVpkRekey.MatchSourceBody([slim,stocky],Part(10,UnitMeshBodyVariant.Any)));
    }
    [Fact] public void VariantsWithDifferentSectionsStillCannotCollapseIntoAny()
    {
        var slim=Part(1,UnitMeshBodyVariant.Slim,"29e947414e07032f-2264");
        var stocky=Part(2,UnitMeshBodyVariant.Stocky,"29e947414e07032f-9999");
        Assert.Null(CliVpkRekey.MatchSourceBody([slim,stocky],Part(10,UnitMeshBodyVariant.Any)));
    }
    [Fact] public void AnyFallbackIsSkippedWhenTheTargetOwnsAConcreteBodyCell()
    {
        var slim=Part(1,UnitMeshBodyVariant.Slim,"29e947414e07032f-2264");
        var stocky=Part(2,UnitMeshBodyVariant.Stocky,"29e947414e07032f-2264");
        // A concrete Stocky/Slim target cell already carries the geometry; filling Any too would draw it twice.
        Assert.Null(CliVpkRekey.MatchSourceBody([slim,stocky],Part(10,UnitMeshBodyVariant.Any),allowAnyFallback:false));
    }
    [Fact] public void WholeRekeyPlanFillsAnAnyOnlyArmCellFromInterchangeableVariants()
    {
        var source=new EquipmentUnitCatalogEntry("source","CustomModel","source",
            [Part(1,UnitMeshPartKind.LeftArm,UnitMeshBodyVariant.Slim,"fp-a"),Part(2,UnitMeshPartKind.LeftArm,UnitMeshBodyVariant.Stocky,"fp-a")]);
        var target=new EquipmentUnitCatalogEntry("aaaaaaaaaaaaaaaa","Armor","TG-8",
            [Part(11,UnitMeshPartKind.LeftArm,UnitMeshBodyVariant.Any)]);
        var (plan,notes,_)=CliVpkRekey.BuildPlan(source,[target]);
        var mapping=Assert.Single(plan.Mappings,item=>item.Source is not null);
        Assert.Equal(UnitMeshBodyVariant.Slim,mapping.Source!.BodyVariant);
        Assert.Contains(notes,note=>note.Contains("只有通用 Unit",StringComparison.Ordinal));
    }
    [Fact] public void WholeRekeyPlanDoesNotWriteAGenericCopyWhenConcreteBodyCellsExist()
    {
        var source=new EquipmentUnitCatalogEntry("source","CustomModel","source",
            [Part(1,UnitMeshPartKind.LeftArm,UnitMeshBodyVariant.Slim,"fp-a"),Part(2,UnitMeshPartKind.LeftArm,UnitMeshBodyVariant.Stocky,"fp-a")]);
        var target=new EquipmentUnitCatalogEntry("aaaaaaaaaaaaaaaa","Armor","kit",
            [Part(11,UnitMeshPartKind.LeftArm,UnitMeshBodyVariant.Slim),Part(12,UnitMeshPartKind.LeftArm,UnitMeshBodyVariant.Stocky),
             Part(13,UnitMeshPartKind.LeftArm,UnitMeshBodyVariant.Any)]);
        var (plan,_,_)=CliVpkRekey.BuildPlan(source,[target]);
        Assert.Equal(2,plan.Mappings.Count(item=>item.Source is not null));
        Assert.DoesNotContain(plan.Mappings,item=>item.Target.BodyVariant==UnitMeshBodyVariant.Any && item.Source is not null);
    }
    [Fact] public void WholeRekeyPlanPreservesBothOriginalHipVariants()
    {
        var source=new EquipmentUnitCatalogEntry("source","CustomModel","source",[Part(1,UnitMeshBodyVariant.Slim),Part(2,UnitMeshBodyVariant.Stocky)]);
        var target=new EquipmentUnitCatalogEntry("aaaaaaaaaaaaaaaa","Armor","target",[Part(11,UnitMeshBodyVariant.Slim),Part(12,UnitMeshBodyVariant.Stocky)]);
        var (plan,_,_)=CliVpkRekey.BuildPlan(source,[target]);
        Assert.Equal(1UL,plan.Mappings.Single(m=>m.Target.BodyVariant==UnitMeshBodyVariant.Slim).Source!.UnitAssetKey.FileId);
        Assert.Equal(2UL,plan.Mappings.Single(m=>m.Target.BodyVariant==UnitMeshBodyVariant.Stocky).Source!.UnitAssetKey.FileId);
    }
    private static EquipmentUnitPart Part(ulong id,UnitMeshBodyVariant body)=>new(new(0xe0a48d0be9a7453f,id),0,0,
        UnitMeshPartKind.Hips,UnitMeshPartLayer.Undergarment,body,"Hips",100,[]);
    private static EquipmentUnitPart Part(ulong id,UnitMeshBodyVariant body,string signature)=>Part(id,body) with { GeometrySignature=signature };
    private static EquipmentUnitPart Part(ulong id,UnitMeshPartKind kind,UnitMeshBodyVariant body,string? signature=null)
        =>new(new(0xe0a48d0be9a7453f,id),0,0,kind,UnitMeshPartLayer.Armor,body,kind.ToString(),100,[])
        { GeometrySignature=signature };
}
