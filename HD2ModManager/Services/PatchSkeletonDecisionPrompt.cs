using System.Windows;
using System.Windows.Controls;
using HD2ModManager.ViewModels;

namespace HD2ModManager.Services;

internal static class PatchSkeletonDecisionPrompt
{
    internal static Task<VpkModelDecision?> ShowAsync(string model,CancellationToken token,
        Func<string,CancellationToken,Task<VpkTargetArmorOption?>> requestTargetArmor,
        Func<double,CancellationToken,Task<VpkOfflineBlinkPrompt.Choice?>>? chooseBlink)
        => CollectAsync(model,new VpkModelDecisionPromptSteps(
            (name,ct)=>ChooseAsync(name,chooseBlink is not null,ct),(name,skeleton,ct)=>ModelScalePrompt.ShowSkeletonAsync(name,ct),
            requestTargetArmor,AnimationThreadCountPrompt.ShowAsync,VpkAnimationBuildService.IsRuntimeAvailable),token,chooseBlink);

    internal static async Task<VpkModelDecision?> CollectAsync(string model,VpkModelDecisionPromptSteps steps,CancellationToken token,
        Func<double,CancellationToken,Task<VpkOfflineBlinkPrompt.Choice?>>? chooseBlink=null)
    {
        token.ThrowIfCancellationRequested();
        var route=await steps.ChooseRoute(model,token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if(route is null) return null;
        // "No" really is byte-preserving import: no scale, target armor, runtime or thread questions.
        if(route==VpkImportRoute.OriginalFormat) return VpkModelDecision.ForImportRoute(VpkImportRoute.OriginalFormat,1.0);
        if(route!=VpkImportRoute.SingleSkeleton) throw new InvalidOperationException("Patch ZIP 只支持单骨架转换或原样导入。");
        return await VpkModelDecisionPrompt.CollectVpkAsync(model,ask:true,
            steps with { ChooseRoute=(_,_)=>Task.FromResult<VpkImportRoute?>(VpkImportRoute.SingleSkeleton) },chooseBlink,token).ConfigureAwait(false);
    }

    internal static StackPanel BuildPanel(string model,Action? yes=null,Action? original=null)
    {
        var panel=new StackPanel { Margin=new Thickness(20) };
        panel.Children.Add(new TextBlock { Text=$"检测到护甲模型「{model}」。\n是：制作单骨架配套，继续询问倍率、替换护甲和动画线程，不额外导入原样包。\n否：原样导入，不调整网格或骨架，也不生成动画。\n取消：中止本次 ZIP 导入。",TextWrapping=TextWrapping.Wrap });
        var make=new Button { Name="CreatePatchSkeletonAnimation",Content="是，制作原模型的骨架动画",
            IsDefault=true,MinHeight=34,Margin=new Thickness(0,16,0,4) };
        make.Click+=(_,_)=>yes?.Invoke();panel.Children.Add(make);
        var keep=new Button { Name="ImportOriginalPatchPackage",Content="否，原样导入",
            MinHeight=34,Margin=new Thickness(0,4,0,4) };
        keep.Click+=(_,_)=>original?.Invoke();panel.Children.Add(keep);
        panel.Children.Add(new Button { Name="CancelPatchSkeletonImport",Content="取消",IsCancel=true,
            MinWidth=70,MinHeight=34,Margin=new Thickness(0,8,0,0),HorizontalAlignment=HorizontalAlignment.Right });
        return panel;
    }

    private static async Task<VpkImportRoute?> ChooseAsync(string model,bool studioShapeKeys,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return await Application.Current.Dispatcher.InvokeAsync(()=>
        {
            token.ThrowIfCancellationRequested();VpkImportRoute? result=null;
            var owner=Application.Current.MainWindow;
            var window=new Window { Title="Patch 护甲骨架转换",Width=560,SizeToContent=SizeToContent.Height,
                ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                ShowInTaskbar=false,Owner=owner?.IsVisible==true ? owner : null };
            var panel=BuildPanel(model,()=>{result=VpkImportRoute.SingleSkeleton;window.DialogResult=true;},
                ()=>{result=VpkImportRoute.OriginalFormat;window.DialogResult=true;});
            if(studioShapeKeys)
                panel.Children.Insert(1,new TextBlock { Margin=new Thickness(0,10,0,0),TextWrapping=TextWrapping.Wrap,
                    Text="检测到 Studio 形态键。眨眼会跟随模型倍率。已验证的独立头盔会在选择替换护甲前询问制作；恢复已有模型时保留原配套。" });
            window.Content=panel;
            using var registration=token.Register(()=>window.Dispatcher.BeginInvoke(new Action(window.Close)));
            window.ShowDialog();return result;
        });
    }
}
