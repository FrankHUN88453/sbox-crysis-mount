// crytek/ice: ice as the game's Ice shader draws it (Shaders/HWScripts/CryFX/Ice.cfx in the installed game): lit like any
// surface, and also glowing from within by the light that scatters through it in its scatter colour, whatever way it
// faces the light; air bubbles seen at four depths under its face; where its layer picture says, its lit face gives way
// to the light inside; the environment mirrored as brightly as it is lit. Its options are the material's own (read from
// its GenMask against the game's Ice.ext); its pictures and values are read from the game's files at run time.
import sbox.surface.v1;

public struct CrytekIce : ISurface
{
	[Group( "Ice", 10 )] Texture2D Color;
	[Group( "Ice", 10 )] Texture2D Normal;
	[Group( "Ice", 10 )] Texture2D Gloss;
	[Group( "Ice", 10 )] Texture2D Bubbles;
	[Group( "Ice", 10 )] Texture2D Layers;
	[Group( "Ice", 10 )] float2 Repeats = 1;

	[Group( "Ice", 20 ), Color] float3 MaterialColor = 1;
	[Group( "Ice", 20 ), Color] float3 SpecularColor = 1;
	[Group( "Ice", 20 ), Color] float3 ScatterColor = float3( 0.14, 0.827, 0.89 );
	[Group( "Ice", 20 ), Range( 0, 1 )] float Smoothness = 0.5;
	[Group( "Ice", 20 ), Range( 0, 2 )] float ReflectAmount = 1;

	// The material's options: air bubbles, the layer picture, the mirrored environment.
	[Group( "Ice", 30 ), Range( 0, 1 )] float HasBubbles = 0;
	[Group( "Ice", 30 ), Range( 0, 1 )] float HasLayers = 0;
	[Group( "Ice", 30 ), Range( 0, 1 )] float Mirrors = 0;
	[Group( "Ice", 30 ), Range( 0, 1 )] float AirBubblesOffsetScale = 0;
	[Group( "Ice", 30 ), Range( 0, 1 )] float AirBubblesVisibility = 0;
	[Group( "Ice", 30 ), Range( 0, 16 )] float AirBubblesTilesScale = 1;
	[Group( "Ice", 30 ), Range( 0, 1 )] float AirBubblesShift = 0.1;

	float3 Inside( SurfaceInput i, float2 uv )
	{
		float3 inside = ScatterColor;
		if ( HasBubbles > 0.5 )
		{
			// Four layers of bubbles, each further under the face and fainter, as the game lays them.
			float2 view = float2( dot( normalize( i.TangentU ), i.View ), dot( normalize( i.TangentV ), i.View ) );
			float3 bubbles = 0;
			for ( int layer = 0; layer < 4; layer++ )
			{
				float deep = layer + 1;
				float2 at = uv - AirBubblesOffsetScale * view * ( deep * deep * 2.0 ) - deep * AirBubblesShift;
				bubbles += i.Sample( Bubbles, at * AirBubblesTilesScale ).rgb * ( 1.0 - layer * AirBubblesVisibility );
			}
			inside += bubbles / 4.0;
		}
		return inside;
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		float2 uv = i.Uv * Repeats;
		float4 picture = i.Sample( Color, uv );
		o.Albedo = picture.rgb * MaterialColor;
		o.Metalness = 0;
		o.Roughness = saturate( 1.0 - Smoothness );
		o.Normal = i.NormalFromMap( i.Sample( Normal, uv ).xyz );
		o.Opacity = 1;
		o.Transmission = 0;
		o.ScreenReflections = false;
	}

	public float4 Shade<L : ISurfaceLighting>( SurfaceInput i, L lighting, inout SurfaceOutput o )
	{
		Evaluate( i, o );
		float2 uv = i.Uv * Repeats;
		float3 gloss = i.Sample( Gloss, uv ).rgb;

		SurfaceOutput lit = lighting.ApplyDecals( o );
		SurfaceLight light = lighting.LightMaterialWithSpecular( lit, SpecularColor * gloss );
		float3 shone = light.Diffuse + light.IndirectDiffuse;
		float3 color = shone * light.DiffuseColor;

		// The light scattered inside: the lights' colour, whichever way the face is turned to them.
		float3 scatter = i.SunColor * Inside( i, uv ) * light.DiffuseColor;
		if ( HasLayers > 0.5 ) color = lerp( color, scatter, i.Sample( Layers, uv ).rgb );
		else color += scatter;

		float3 shine = light.Specular;
		if ( Mirrors > 0.5 ) shine += lighting.Environment( lit.Normal, lit.Roughness ) * shone * ReflectAmount;
		color += shine + lit.Emission;
		if ( lighting.FogEnabled() ) color = lighting.VolumetricFog( lighting.Fog( color ) );
		return float4( color, 1 );
	}
}
