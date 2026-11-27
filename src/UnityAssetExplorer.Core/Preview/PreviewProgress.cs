namespace UnityAssetExplorer.Core.Preview;

/// <summary>Optional UI-neutral progress for long preview preparation (model/audio/video).</summary>
public readonly record struct PreviewProgress(string Stage, double Fraction);
