using System.Windows.Controls;
using System.Windows.Forms.Integration;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using UnityAssetExplorer.Core.IO;
using UnityAssetExplorer.Core.Preview;
using WinForms = System.Windows.Forms;

namespace UnityAssetExplorer.App.Ui;

/// <summary>
/// WPF Viewport3D model viewer. WPF 3D uses the same Direct3D/software pipeline as the rest of
/// the desktop stack, so it does not require an OpenGL 3.3 driver/context. Core has already
/// prepared world-space buffers and textures; this control only builds frozen WPF geometry.
/// </summary>
internal sealed class ModelViewer : WinForms.UserControl
{
    private readonly ElementHost _host;
    private readonly Viewport3D _viewport;
    private readonly Grid _surface;
    private readonly PerspectiveCamera _camera = new() { FieldOfView = 45 };
    private readonly ModelVisual3D _root = new();
    private readonly WinForms.Label _message;
    private ModelPreviewScene? _scene;
    private Point3D _center;
    private double _radius = 1;
    private double _yaw = 0.6;
    private double _pitch = 0.35;
    private double _zoom = 2.4;
    private System.Windows.Point _lastMouse;
    private bool _orbiting;

    public ModelViewer()
    {
        BackColor = System.Drawing.SystemColors.ControlDark;
        _viewport = new Viewport3D { ClipToBounds = true };
        _viewport.Camera = _camera;
        var lights = new Model3DGroup();
        lights.Children.Add(new AmbientLight(System.Windows.Media.Color.FromRgb(90, 90, 90)));
        lights.Children.Add(new DirectionalLight(System.Windows.Media.Color.FromRgb(220, 220, 220), new Vector3D(-0.4, -0.8, -0.5)));
        lights.Children.Add(new DirectionalLight(System.Windows.Media.Color.FromRgb(100, 100, 100), new Vector3D(0.5, -0.2, 0.6)));
        lights.Freeze();
        _root.Content = lights;
        _viewport.Children.Add(_root);

        // A hit-testable background makes orbiting work anywhere in the preview, not only when
        // the pointer is exactly over a triangle.
        var surface = new Grid { Background = new SolidColorBrush(System.Windows.SystemColors.ControlDarkColor) };
        surface.Children.Add(_viewport);
        surface.MouseDown += OnMouseDown;
        surface.MouseMove += OnMouseMove;
        surface.MouseUp += OnMouseUp;
        surface.MouseWheel += OnMouseWheel;
        surface.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) ResetView(); };
        _surface = surface;

        _host = new ElementHost { Dock = WinForms.DockStyle.Fill, Child = surface };
        Controls.Add(_host);
        _message = new WinForms.Label
        {
            Dock = WinForms.DockStyle.Fill,
            TextAlign = System.Drawing.ContentAlignment.MiddleCenter,
            ForeColor = System.Drawing.SystemColors.ControlLightLight,
            BackColor = System.Drawing.SystemColors.ControlDark,
            Text = AppI18n.T("app.model.none"),
        };
        Controls.Add(_message);
        _message.BringToFront();
    }

    public void Clear()
    {
        _scene = null;
        _root.Content = null;
        _message.Text = AppI18n.T("app.model.none");
        _message.Visible = true;
        _message.BringToFront();
    }

    public void SetScene(ModelPreviewScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _scene = scene;
        _center = new Point3D(scene.Center.X, scene.Center.Y, scene.Center.Z);
        _radius = Math.Max(0.0001, scene.Radius);
        ResetView();
        try
        {
            _root.Content = BuildModel(scene);
            _message.Visible = !scene.HasGeometry;
            _message.Text = scene.HasGeometry ? AppI18n.T("app.model.none") : AppI18n.T("app.model.noMesh");
            if (!scene.HasGeometry) _message.BringToFront();
        }
        catch (Exception ex)
        {
            _root.Content = null;
            _message.Text = AppI18n.T("app.model.failed", ex.Message);
            _message.Visible = true;
            _message.BringToFront();
        }
    }

    private static Model3DGroup BuildModel(ModelPreviewScene scene)
    {
        var group = new Model3DGroup();
        group.Children.Add(new AmbientLight(System.Windows.Media.Color.FromRgb(90, 90, 90)));
        group.Children.Add(new DirectionalLight(System.Windows.Media.Color.FromRgb(220, 220, 220),
            new Vector3D(-0.4, -0.8, -0.5)));
        group.Children.Add(new DirectionalLight(System.Windows.Media.Color.FromRgb(100, 100, 100),
            new Vector3D(0.5, -0.2, 0.6)));
        var textures = new Dictionary<int, ImageBrush>();
        foreach (var mesh in scene.Meshes)
        {
            var positions = new Point3DCollection(mesh.Positions.Length / 3);
            for (var i = 0; i < mesh.Positions.Length; i += 3)
                positions.Add(new Point3D(mesh.Positions[i], mesh.Positions[i + 1], mesh.Positions[i + 2]));
            var normals = new Vector3DCollection();
            if (mesh.Normals is { } values)
                for (var i = 0; i < values.Length; i += 3)
                    normals.Add(new Vector3D(values[i], values[i + 1], values[i + 2]));
            var uvs = new PointCollection();
            if (mesh.Uvs is { } uvValues)
                for (var i = 0; i < uvValues.Length; i += 2)
                    uvs.Add(new System.Windows.Point(uvValues[i], uvValues[i + 1]));
            foreach (var primitive in mesh.Primitives)
            {
                if (primitive.Indices.Length < 3) continue;
                var indices = new Int32Collection(primitive.Indices.Select(static value => checked((int)value)));
                var geometry = new MeshGeometry3D
                {
                    Positions = positions,
                    TriangleIndices = indices,
                };
                if (normals.Count > 0) geometry.Normals = normals;
                if (uvs.Count > 0) geometry.TextureCoordinates = uvs;
                geometry.Freeze();
                var material = CreateMaterial(scene, primitive.Material, textures);
                group.Children.Add(new GeometryModel3D
                {
                    Geometry = geometry,
                    Material = material,
                    BackMaterial = material,
                });
            }
        }
        group.Freeze();
        return group;
    }

    private static DiffuseMaterial CreateMaterial(ModelPreviewScene scene, int materialIndex,
        Dictionary<int, ImageBrush> textures)
    {
        var material = materialIndex >= 0 && materialIndex < scene.Materials.Count
            ? scene.Materials[materialIndex] : null;
        if (material is null) return new DiffuseMaterial(new SolidColorBrush(System.Windows.Media.Color.FromRgb(210, 210, 210)));
        var pixels = material.TextureRgba;
        if (pixels is null && material.TextureSource is { } textureSource)
        {
            // The decoded RGBA lives in the session VFS; copy it only for this WPF upload and let
            // the preview scene release the lease when the preview is replaced.
            pixels = new byte[checked((int)textureSource.Length)];
            textureSource.ReadExactly(0, pixels);
        }
        if (pixels is not null && material.TextureWidth > 0 && material.TextureHeight > 0)
        {
            if (!textures.TryGetValue(materialIndex, out var brush))
            {
                var bgra = new byte[pixels.Length];
                for (var i = 0; i + 3 < pixels.Length; i += 4)
                {
                    bgra[i] = pixels[i + 2];
                    bgra[i + 1] = pixels[i + 1];
                    bgra[i + 2] = pixels[i];
                    bgra[i + 3] = pixels[i + 3];
                }
                var source = BitmapSource.Create(material.TextureWidth, material.TextureHeight, 96, 96,
                    PixelFormats.Bgra32, null, bgra, material.TextureWidth * 4);
                source.Freeze();
                brush = new ImageBrush(source) { Stretch = Stretch.Fill };
                brush.Freeze();
                textures.Add(materialIndex, brush);
            }
            return new DiffuseMaterial(brush);
        }
        var color = material.BaseColor;
        var solid = new SolidColorBrush(System.Windows.Media.Color.FromRgb(ToByte(color[0]), ToByte(color[1]), ToByte(color[2])));
        solid.Freeze();
        return new DiffuseMaterial(solid);
    }

    private static byte ToByte(float value) => (byte)Math.Clamp((int)Math.Round(value * 255), 0, 255);

    private void ResetView()
    {
        _yaw = 0.6;
        _pitch = 0.35;
        _zoom = 2.4;
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        var distance = Math.Max(_radius * 0.05, _radius * _zoom);
        var direction = new Vector3D(
            Math.Cos(_pitch) * Math.Sin(_yaw),
            Math.Sin(_pitch),
            Math.Cos(_pitch) * Math.Cos(_yaw));
        _camera.Position = _center + direction * distance;
        _camera.LookDirection = _center - _camera.Position;
        _camera.UpDirection = new Vector3D(0, 1, 0);
        _camera.NearPlaneDistance = Math.Max(0.0001, _radius * 0.01);
        _camera.FarPlaneDistance = Math.Max(1, _radius * 100);
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
        _orbiting = true;
        _lastMouse = e.GetPosition(_surface);
        _surface.CaptureMouse();
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_orbiting) return;
        var point = e.GetPosition(_surface);
        var dx = point.X - _lastMouse.X;
        var dy = point.Y - _lastMouse.Y;
        _lastMouse = point;
        _yaw -= dx * 0.01;
        _pitch = Math.Clamp(_pitch + dy * 0.01, -1.45, 1.45);
        UpdateCamera();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        _orbiting = false;
        _surface.ReleaseMouseCapture();
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        _zoom *= e.Delta > 0 ? 0.9 : 1.1;
        _zoom = Math.Clamp(_zoom, 0.25, 20);
        UpdateCamera();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _root.Content = null;
            _host.Dispose();
        }
        base.Dispose(disposing);
    }
}
