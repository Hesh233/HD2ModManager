using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using HD2ModManager.Services;

namespace HD2ModManager.Views;

/// <summary>
/// 倍率视界对比控件：左右两个同机位、同缩放的正视正交视口。
/// 左侧把输入模型几何按倍率做 ScaleTransform3D；右侧把 B-01 静态参考图贴在一块平面上，
/// 并按图中人形实际像素高度归一化到同样的世界身高 —— 因此倍率 1.000 时两者大小直接可比。
/// 改倍率只动左侧模型的 Transform，两个摄像机与右侧参考图全程不变。
/// </summary>
public sealed partial class ScaleVisionCompareControl : UserControl
{
    private readonly ScaleTransform3D _modelScale = new(1, 1, 1);
    private readonly double _unscaledHeight;
    private (int Left, int Top, int Right, int Bottom)? _referenceFigure;
    private BitmapImage? _referenceBitmap;

    public ScaleVisionCompareControl()
    {
        InitializeComponent();
        BuildViewports();
        LoadReferenceImage();
        ReferenceCaption.Text = $"B-01 {Metres(ScalePreviewMesh.RefHeight)} · 固定参考，同一镜头";
        // 右侧 2D 参考图按当前视口尺寸与共用相机换算，窗口缩放时重新布局。
        ReferenceViewport.SizeChanged += (_, _) => LayoutReferenceImage();
    }

    internal ScaleVisionCompareControl(ScalePreviewMesh preview) : this()
    {
        var count = preview.Indices.Length / 3;
        SourceCaption.Text = $"{preview.SourceDescription} · {count:N0} 三角面"
            + (count < preview.OriginalTriangleCount ? "（预览抽稀）" : string.Empty);
        _unscaledHeight = BuildModel(preview);
        SetScale(1.0);
    }

    /// <summary>只改模型缩放，摄像机与参考图保持不变。</summary>
    public void SetScale(double multiplier)
    {
        if (!double.IsFinite(multiplier) || multiplier <= 0) return;
        _modelScale.ScaleX = _modelScale.ScaleY = _modelScale.ScaleZ = multiplier;
        var scale = $"倍率 {multiplier.ToString("0.###", CultureInfo.InvariantCulture)}";
        ScaleCaption.Text = _unscaledHeight > 0 ? $"{scale} · 模型高 {Metres(_unscaledHeight * multiplier)}" : scale;
    }

    private static string Metres(double value) => value.ToString("0.000", CultureInfo.InvariantCulture) + " m";

    /// <summary>两个视口共用完全相同的正面正交镜头参数。</summary>
    private static OrthographicCamera CreateFrontCamera()
        => new()
        {
            Position = new Point3D(0, ScalePreviewMesh.RefHeight * 0.5, 6),
            LookDirection = new Vector3D(0, 0, -1),
            UpDirection = new Vector3D(0, 1, 0),
            Width = ScalePreviewMesh.RefHeight * 1.35,
            NearPlaneDistance = 0.1,
            FarPlaneDistance = 100,
        };

    private void BuildViewports()
    {
        ModelViewport.Camera = CreateFrontCamera();
        ReferenceViewport.Camera = CreateFrontCamera();
        ModelViewport.Children.Add(new ModelVisual3D { Content = CreateLights() });
        ReferenceViewport.Children.Add(new ModelVisual3D { Content = CreateLights() });
    }

    private static Model3DGroup CreateLights() => new()
    {
        Children =
        {
            new AmbientLight(Color.FromRgb(190, 196, 205)),
            new DirectionalLight(Color.FromRgb(255, 255, 255), new Vector3D(0.4, -0.6, -1)),
        }
    };

    private double BuildModel(ScalePreviewMesh preview)
    {
        var positions = new Point3DCollection(preview.Positions.Length / 3);
        for (var i = 0; i + 2 < preview.Positions.Length; i += 3)
            positions.Add(new Point3D(preview.Positions[i], preview.Positions[i + 1], preview.Positions[i + 2]));

        var mesh = new MeshGeometry3D { Positions = positions };
        foreach (var index in preview.Indices) mesh.TriangleIndices.Add(index);
        mesh.Freeze();

        // 纯几何：中性纯色材质、不加载任何贴图；双面渲染避免朝向不同看不到模型。
        var material = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(0x4F, 0x7D, 0xB4)));
        ModelViewport.Children.Add(new ModelVisual3D
        {
            Content = new GeometryModel3D(mesh, material) { BackMaterial = material, Transform = _modelScale }
        });
        return mesh.Bounds.SizeY;
    }

    private void LoadReferenceImage()
    {
        BitmapImage? image = null;
        try
        {
            var uri = new Uri("pack://application:,,,/HD2ModManager;component/Resources/ScaleReference/b01-front-reference.png", UriKind.Absolute);
            var info = Application.GetResourceStream(uri);
            if (info is not null)
            {
                image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = info.Stream;
                image.EndInit();
                image.Freeze();
            }
        }
        catch { image = null; }

        if (image is null)
        {
            ReferenceFallback.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var figure = DetectFigureBounds(image);
            _referenceBitmap = image;
            _referenceFigure = figure;
            // 2D 叠加层是主显示路径，避免部分硬件/驱动下 3D texture material 渲染成空白。
            ReferenceImage.Source = image;
            ReferenceImage.Visibility = Visibility.Visible;
            LayoutReferenceImage();
            // 3D 平面保留作镜头一致性的几何表达与兜底；2D 图不透明时会覆盖它。
            BuildReferencePlane(image, figure);
        }
        catch
        {
            ReferenceImage.Visibility = Visibility.Collapsed;
            // 图片解码异常时退化为按整张图铺满，仍不阻断倍率输入。
            ReferenceFallback.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// 把参考图按左侧同一台正交相机的投影换算到屏幕像素：
    /// 人形高度（RefHeight 世界单位）在两边占同样的像素高度，改窗口大小时仍保持一致。
    /// </summary>
    private void LayoutReferenceImage()
    {
        if (_referenceBitmap is null || _referenceFigure is not { } figure) return;
        var viewportWidth = ReferenceViewport.ActualWidth;
        if (viewportWidth <= 0 || _referenceBitmap.PixelWidth <= 0 || _referenceBitmap.PixelHeight <= 0) return;
        var cameraWidth = ((OrthographicCamera)ReferenceViewport.Camera).Width;
        if (cameraWidth <= 0) return;

        var figureHeight = Math.Max(1, figure.Bottom - figure.Top + 1);
        var scale = viewportWidth / cameraWidth * (ScalePreviewMesh.RefHeight / figureHeight);
        var width = _referenceBitmap.PixelWidth * scale;
        var height = _referenceBitmap.PixelHeight * scale;
        ReferenceImage.Width = width;
        ReferenceImage.Height = height;

        // Image 默认以自身中心对齐 Grid 中心；这里平移让人形中心（而不是图片中心）落在镜头中心。
        var cx = (figure.Left + figure.Right) / 2.0;
        var cy = (figure.Top + figure.Bottom) / 2.0;
        ReferenceImage.RenderTransform = new TranslateTransform(
            (_referenceBitmap.PixelWidth / 2.0 - cx) * scale,
            (_referenceBitmap.PixelHeight / 2.0 - cy) * scale);
    }

    /// <summary>以四角背景色为基准，找出非背景人形的像素包围盒（PNG 通常有留白）。</summary>
    private static (int Left, int Top, int Right, int Bottom) DetectFigureBounds(BitmapImage image)
    {
        var width = image.PixelWidth;
        var height = image.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        var writable = new WriteableBitmap(image);
        writable.CopyPixels(pixels, stride, 0);

        int At(int x, int y)
        {
            var offset = y * stride + x * 4;
            return (pixels[offset] << 16) | (pixels[offset + 1] << 8) | pixels[offset + 2];
        }

        var background = At(0, 0);
        bool IsFigure(int x, int y)
        {
            var c = At(x, y);
            var dr = Math.Abs(((c >> 16) & 0xFF) - ((background >> 16) & 0xFF));
            var dg = Math.Abs(((c >> 8) & 0xFF) - ((background >> 8) & 0xFF));
            var db = Math.Abs((c & 0xFF) - (background & 0xFF));
            return dr > 14 || dg > 14 || db > 14;
        }

        var left = width; var top = height; var right = -1; var bottom = -1;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (IsFigure(x, y))
                {
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }

        if (right < left || bottom < top) return (0, 0, width - 1, height - 1);
        return (left, top, right, bottom);
    }

    /// <summary>把 PNG 贴到平面上，并让人形像素身高对应 RefHeight 世界单位。</summary>
    private void BuildReferencePlane(BitmapImage image, (int Left, int Top, int Right, int Bottom) figure)
    {
        var width = image.PixelWidth;
        var height = image.PixelHeight;
        var figureHeight = Math.Max(1, figure.Bottom - figure.Top + 1);
        var worldPerPixel = ScalePreviewMesh.RefHeight / figureHeight;
        var centerX = (figure.Left + figure.Right) / 2.0;
        var centerY = (figure.Top + figure.Bottom) / 2.0;

        double X(double px) => (px - centerX) * worldPerPixel;
        double Y(double py) => ScalePreviewMesh.RefHeight * 0.5 - (py - centerY) * worldPerPixel;

        var mesh = new MeshGeometry3D
        {
            Positions = new Point3DCollection
            {
                new(X(0), Y(0), 0),
                new(X(width), Y(0), 0),
                new(X(width), Y(height), 0),
                new(X(0), Y(height), 0),
            },
            TextureCoordinates = new PointCollection
            {
                new(0, 0), new(1, 0), new(1, 1), new(0, 1),
            },
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 },
        };
        mesh.Freeze();

        var brush = new ImageBrush(image) { Stretch = Stretch.Fill, Viewbox = new Rect(0, 0, 1, 1) };
        if (brush.CanFreeze) brush.Freeze();
        // 自发光材质：静态参考图不受左侧灯光影响，保持原图灰度。
        var material = new EmissiveMaterial(brush);
        ReferenceViewport.Children.Add(new ModelVisual3D
        {
            Content = new GeometryModel3D(mesh, material) { BackMaterial = material }
        });
    }
}
