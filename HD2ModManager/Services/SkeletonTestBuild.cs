namespace HD2ModManager.Services;

/// <summary>骨架测试版的启动说明、版本展示与更新策略；后续同步上游代码时保留此分支约束。</summary>
internal static class SkeletonTestBuild
{
    public const string RepairVersion = "1.4";
    public const string HomeTitle = "骨架测试版本管理器：" + RepairVersion;
    public const string ReleaseNotes =
        "修复：\n"
        + "1.多套自定义骨架兼容，需要重新打包\n"
        + "2.物理性能优化\n"
        + "3.全护甲映射兼容MDL加载器\n"
        + "4.当前最新物理包为R29，后续可能还有新的版本"
        + "新增\n"
        + "1208动画mod修复功能(先导入动画mod->点击详情->点击修复动画按钮)\n"
        + "设置界面一键同步物理/骨架配置\n"
        + "设置界面添加开关，导入前可以检查实际模型放大倍率\n"
        + "导入动画mod转换功能\n"
        + "导入眨眼功能\n"
        + "blender物理插件开发支持4.0-4.3\n";
    public const string NoticeTitle = "骨架测试版本";
    public const string NoticeText =
        "此为全量动画转换的骨架测试版本，使用自定义骨架，有效解性能、体型、双开门、陷地问题。\n"
        + "物理模式当前使用R29，请使用安装路径“运行时配套\\物理运行时.zip”，使用MDL3 dev67加载器，不兼容缩肩mod和ias\n"
        + "若遇到没有更换/幻化护甲的情况，先确定已部署lua，需要点击骨架和物理配置同步\n"
        + "如果出现骨架没生效的问题，在配置页点击「骨架和物理配置同步」，再点「应用到游戏」\n"        
        + "F9开关面板，设置幻化，关闭物理可恢复到不装mod的性能\n";


    // 不接收上游程序更新，避免覆盖本地骨架扩展；停用运行时而不重写用户已保存的更新偏好。
    public static bool UpdatesEnabled => false;

    // 骨架修复版本独立于上游 GUI 的 SemVer；更新修复说明时同时维护此版本与打包元数据。
    public static string VersionText(string version) => $"骨架修复{RepairVersion}";
}
