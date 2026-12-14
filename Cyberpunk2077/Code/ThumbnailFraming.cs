namespace Cyberpunk2077;

// Not EditorOnly: that is stripped when the prefab loads into the cache scene its thumbnail is rendered from
static class ThumbnailFraming
{
	public static void Add( GameObject root, Angles angles )
	{
		var camera = new GameObject( root, true, "Thumbnail" ) { LocalRotation = angles };
		var thumbnail = camera.AddComponent<ThumbnailCamera>();
		thumbnail.FitToBounds = true;
		thumbnail.FieldOfView = 20;
		thumbnail.Padding = 0.08f;
	}
}
