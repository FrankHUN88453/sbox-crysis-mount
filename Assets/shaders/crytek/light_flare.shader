// crytek/light_flare: the glow round a lamp, as the game's LightFlares shader draws it (its compiled form in the installed
// game's shader cache: lightflares@LightFlareVS and @LightFlarePS): a square facing the eye at the lamp, its picture
// faded from the middle out by 1 - r, doubled and tinted by the flare's colour, added to what lies behind it. The game
// sizes it on screen from the lamp's corona scale; here it is sized in the world, growing with the distance as the
// lamp's corona distance factor says. The picture and colours are read from the game's files at run time.
import sbox.surface.v1;

[NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekLightFlare : ISurface
{
	[Feature, Blend( BlendMode.Additive )] bool Glow;

	[Group( "Flare", 10 )] Texture2D Color;
	[Group( "Flare", 20 ), Color] float3 FlareColor = 1;
	// Its half width in world units at the lamp, and how much it grows with each world unit of distance.
	[Group( "Flare", 30 )] float Size = 12;
	[Group( "Flare", 30 )] float Growth = 0.02;
	// How far towards the eye it is drawn, in world units, so the lamp's own glass does not hide it.
	[Group( "Flare", 30 )] float Lift = 8;
	[Group( "Flare", 40 ), Range( 0, 8 )] float BrightnessScale = 1;

	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		float3 centre = v.ObjectOrigin;
		float3 toEye = v.Camera - centre;
		float distance = length( toEye );
		float3 f = toEye / max( distance, 0.001 );
		float3 up = abs( f.z ) > 0.99 ? float3( 1, 0, 0 ) : float3( 0, 0, 1 );
		float3 right = normalize( cross( up, f ) );
		up = cross( f, right );
		float half = Size + Growth * distance;
		float2 corner = v.Uv * 2.0 - 1.0;
		v.Position = centre + f * min( Lift, distance * 0.5 ) + ( right * corner.x - up * corner.y ) * half;
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		o.Albedo = 0;
		o.Metalness = 0;
		o.Roughness = 1;
		o.Unlit = true;
		o.Specular = false;
		o.ScreenReflections = false;
		o.Transmission = 0;
		o.Opacity = 1;
	}

	public float4 Shade<L : ISurfaceLighting>( SurfaceInput i, L lighting, inout SurfaceOutput o )
	{
		Evaluate( i, o );
		float2 c = i.Uv * 2.0 - 1.0;
		float fade = max( 1.0 - length( c ), 0.0 );
		float3 picture = i.Sample( Color, i.Uv ).rgb;
		return float4( picture * fade * 2.0 * FlareColor * BrightnessScale, 1 );
	}
}
