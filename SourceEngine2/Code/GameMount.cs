using Sandbox;
using Sandbox.Mounting;
using System.Threading.Tasks;

namespace SourceEngine2;

/// <summary>Mount compiled model, animation and surface assets from a Source 2 game's Steam installation.</summary>
public abstract partial class GameMount : BaseGameMount
{
	/// <summary>The directory VPK or loose assets folder, relative to the Steam installation directory.</summary>
	protected abstract string ContentPath { get; }

	protected virtual string[] DependencyArchives => ["game/core/pak01_dir.vpk"];

	/// <summary>The Steam application that provides the content.</summary>
	public abstract override long? SteamAppId { get; }

	protected virtual string FindDependency( string path ) => GetByPath( $"mount://{Ident}/{path}" )?.Path;

	string FindMaterial( string modelPath, string path ) => FindDependency( path ) ?? FindMaterialFallback( modelPath, path );

	// Some shipped models reference materials that moved. Try game-specific aliases after the authored path.
	protected virtual string FindMaterialFallback( string modelPath, string path ) => null;

	BaseFileSystem files;
	Content content;

	protected override void Initialize( InitializeContext context )
	{
		files = SteamAppId is long appId ? context.GetFileSystem( appId ) : null;
		IsInstalled = files is not null && (files.FileExists( ContentPath ) || files.DirectoryExists( ContentPath ));
	}

	protected override Task Mount( MountContext context )
	{
		content = new Content( files );
		content.Index( context, ContentPath, DependencyArchives );
		IsMounted = true;
		return Task.CompletedTask;
	}

	protected override void Shutdown()
	{
		content?.Dispose();
		content = null;
	}
}
