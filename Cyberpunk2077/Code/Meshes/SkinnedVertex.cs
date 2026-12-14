using System.Runtime.InteropServices;

namespace Cyberpunk2077;

[StructLayout( LayoutKind.Sequential )]
internal struct SkinnedVertex
{
	public SkinnedVertex( in Vertex vertex, Color32 bones, Color32 weights )
	{
		Position = vertex.Position;
		Color = vertex.Color;
		Normal = vertex.Normal;
		TexCoord0 = vertex.TexCoord0;
		TexCoord1 = vertex.TexCoord1;
		Tangent = vertex.Tangent;
		BlendIndices = bones;
		BlendWeights = weights;
	}

	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Color] public Color32 Color;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.TexCoord( 0 )] public Vector4 TexCoord0;
	[VertexLayout.TexCoord( 1 )] public Vector4 TexCoord1;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.BlendIndices] public Color32 BlendIndices;
	[VertexLayout.BlendWeight] public Color32 BlendWeights;
}
