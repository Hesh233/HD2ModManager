using System.IO;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services;

/// <summary>Synchronize an explicitly chosen armor target in the draft registry. Never applies/deploys.</summary>
internal static class IndependentTargetMappingService
{
    internal sealed record Plan(RuntimeArmorRegistryDocument Document,int ChangedTargets,int RegisteredModels);

    internal static Plan BuildPlan(RuntimeArmorRegistryDocument current,
        IReadOnlyList<(uint? Target,RuntimeArmorRegistryModel Model)> requests,bool changeMappings)
    {
        var models=current.ModelDefinitions.ToList();var mappings=current.Mappings.ToList();
        var changed=0;var registered=0;
        foreach(var request in requests)
        {
            var modelIndex=models.FindIndex(m=>m.Key==request.Model.Key);
            if(modelIndex<0){models.Add(request.Model);registered++;}
            else models[modelIndex]=request.Model;
            if(!changeMappings || !current.Enabled || request.Target is null)continue;
            var indices=mappings.Select((value,index)=>(value,index)).Where(x=>x.value.TargetItemId==request.Target).ToArray();
            if(indices.Length>1)throw new InvalidDataException("目标护甲存在多重映射，不能猜测覆盖。");
            var replacement=new RuntimeArmorRegistryMapping(request.Target.Value,ModelKey:request.Model.Key);
            if(indices.Length==0){mappings.Add(replacement);changed++;}
            else if(indices[0].value.SourceItemId is not null || indices[0].value.ModelKey!=request.Model.Key)
            {mappings[indices[0].index]=replacement;changed++;}
        }
        // Construct, do not use `with`: derived ModelDefinitions/override lists must match constructor values.
        return new(new RuntimeArmorRegistryDocument(current.Revision,current.Enabled,mappings,models,
            current.PieceOverrideDefinitions,current.TargetModeDefinitions,current.CompositionMode),changed,registered);
    }

    internal static async Task SynchronizeAsync(ModLibraryService library,
        IReadOnlyList<(ModNode Model,string TargetArchive)> targets,Action<string>? stage,CancellationToken token)
    {
        if(targets.Count==0)return;
        var service=CoreServices.CreateRuntimeArmorRegistryService(SettingsService.CreateStoragePaths());
        var snapshot=await service.ReadSnapshotAsync(token).ConfigureAwait(false);
        var catalog=await service.ReadArmorCatalogAsync(token).ConfigureAwait(false);
        var requests=new List<(uint?,RuntimeArmorRegistryModel)>();
        foreach(var (node,archive) in targets)
        {
            var directory=IndependentSkeletonWorkflowService.DirectoryOf(library,node);
            if(IndependentSkeletonWorkflowService.ModelPayload(directory) is null)continue;
            var model=VpkCustomModelFile.TryReadModel(directory)
                ?? throw new InvalidDataException("独立模型缺少真实 custom-model 注册，未修改映射。");
            // Native-first uses the wardrobe intent and the active profile at deployment.
            // Do not create a second writer in the legacy replacement registry.
            if(NativeFirstArmorMode.AppliesTo(directory) || string.IsNullOrWhiteSpace(archive)
                || RuntimeArmorRegistryService.TryReadCustomModelKey(archive,out _))
            {requests.Add((null,model));continue;}
            var matches=catalog.Where(c=>c.ArchiveId.Equals(archive,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(matches.Length!=1)throw new InvalidDataException("目标护甲没有唯一权威条目，未修改外置映射："+archive);
            requests.Add((matches[0].ItemId,model));
        }
        if(requests.Count==0)return;
        var plan=BuildPlan(snapshot.Document,requests,SettingsService.GetArmorMappingMode().UsesRuntimeLua());
        var known=snapshot.Document.ModelDefinitions.Select(m=>m.Key).ToHashSet(StringComparer.Ordinal);
        await service.SaveWorkspacePreservingExternalModelsAsync(plan.Document,known,token).ConfigureAwait(false);
        stage?.Invoke($"已登记真实模型并同步 {plan.ChangedTargets} 个选中护甲映射；其他映射/部位自定义保持，待手动应用。");
    }

    internal static async Task SynchronizeCurrentAsync(ModLibraryService library,ModNode model,Action<string>? stage,CancellationToken token)
    {
        var directory=IndependentSkeletonWorkflowService.DirectoryOf(library,model);
        var wardrobe=await VpkModWardrobeService.ReadAsync(directory,token).ConfigureAwait(false);
        await SynchronizeAsync(library,[(model,wardrobe.TargetArmorArchiveId??string.Empty)],stage,token).ConfigureAwait(false);
    }
}
