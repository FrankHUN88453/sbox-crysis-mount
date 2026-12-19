// crytek/shore_wave: the white water a level rolls in to its shores (the strips the terrain file lists, drawn with the
// game's textures/defaults/water_wave.dds). The picture's own alpha thins across the strip; the strip's two ends and its
// sides are faded out by the vertex colour's alpha the mount writes, so the crest has no cut edge where it ends.
import sbox.surface.v1;

public struct CrytekShoreFoam
{
	public float4 Color : COLOR0;
}

[Features( FeatureSet.Common ), VertexLayout( VertexLayout.Common ), Stream( Stream.Color ), NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekShoreWave : ISurface
{
	typealias Varyings = CrytekShoreFoam;

	[Feature, Blend( BlendMode.Alpha )] bool Glow;

	[Group( "Wave", 10 )] Texture2D Color;
	[Group( "Wave", 20 ), Color] float3 TintColor = float3( 0.92, 0.96, 1.0 );
	[Group( "Wave", 30 ), Range( 0, 1 )] float OpacityScale = 1;
	// How soft the crest's edge is: the picture's alpha is raised to this power once faded, so a thin rim stays clear.
	[Group( "Wave", 30 ), Range( 0.2, 4 )] float EdgeSoftness = 1.5;

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float4 picture = i.Sample( Color, i.Uv );
		float fade = saturate( i.Varyings.Color.a );
		float alpha = pow( saturate( picture.a * fade ), EdgeSoftness ) * OpacityScale * i.VertexTint.a;

		o.Albedo = picture.rgb * TintColor;
		o.Metalness = 0;
		o.Roughness = 0.6;
		o.Fog = true;
		o.Transmission = 0;
		o.Opacity = alpha;
	}
}
