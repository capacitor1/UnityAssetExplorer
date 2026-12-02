namespace UnityAssetExplorer.Core.Assets.Texture3D;

/// <summary>
/// Standalone volume container. DDS keeps the Documented DirectX volume layout and is the
/// default; KTX2 is the cross-platform alternative. Both are written losslessly from the
/// serialized GraphicsFormat bytes.
/// </summary>
public enum Texture3DExportFormat
{
    Dds = 0,
    Ktx2 = 1,
}
