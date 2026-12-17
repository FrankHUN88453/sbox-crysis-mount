// crytek/cloak: what the Crytek mount draws a cloaked suit, its arms and the weapon in its hands with. Nothing of the
// model's own colour is left: what lies behind it is drawn on it, bent a little by its shape and by a weave of cells,
// split into fine lines across the screen, with a faint cold light at its outline. While the cloak comes up or goes
// down, blue sparks run over it.
// Written for this mount after how the game's cloak looks. The pictures it uses (the weave, the noise, the colour of the
// sparks) are read from the installed game at run time.
import sbox.surface.v1;

[DepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "bWantsFBCopyTexture" )]
public struct CrytekCloak : ISurface
{
	[Engine( EngineResource.FrameBufferCopy )] Texture2D CloakFrameBuffer;
	[Sampler( Filter.Trilinear, Address.Mirror )] SamplerState CloakMirror;

	// The game's weave of cells (a relief picture), its slow noise, and the colours its sparks run through.
	[Group( "Cloak", 10 )] Texture2D Weave;
	[Group( "Cloak", 10 )] Texture2D Noise;
	[Group( "Cloak", 10 )] Texture2D SparkColors;

	// How far what lies behind is bent, how strongly the weave shows (and splits the colours when it is full),
	// how much of the weave is let through regardless, and how strong the sparks are. Bent at 0 the model is a
	// clear hole in the view.
	[Group( "Cloak", 20 ), Range( 0, 2 )] float Bend = 1;
	[Group( "Cloak", 20 ), Range( 0, 1 )] float Weaving = 1;
	[Group( "Cloak", 20 ), Range( -1, 1 )] float WeaveOpen = 0;
	[Group( "Cloak", 20 ), Range( 0, 2 )] float Sparks = 0;
	[Group( "Cloak", 20 ), Range( 0, 2 )] float Light = 0.5;

	// How many weave cells and sparks to a metre of the model.
	[Group( "Cloak", 30 ), Range( 1, 100 )] float WeaveRepeats = 30;
	[Group( "Cloak", 30 ), Range( 0.1, 20 )] float SparkSize = 1;

	// At 1 nothing is drawn: the material only stands across the whole view, so the engine copies all of the frame
	// for the cloak, as the game's scene copy holds all of it.
	[Group( "Cloak", 40 ), Range( 0, 1 )] float Unseen = 0;

	static float Hash( float3 p )
	{
		p = frac( p * 0.3183099 + 0.1 );
		p *= 17.0;
		return frac( p.x * p.y * p.z * ( p.x + p.y + p.z ) );
	}

	/// Smooth noise through space, 0..1.
	static float Noise3( float3 x )
	{
		float3 p = floor( x );
		float3 f = frac( x );
		f = f * f * ( 3.0 - 2.0 * f );
		return lerp( lerp( lerp( Hash( p + float3( 0, 0, 0 ) ), Hash( p + float3( 1, 0, 0 ) ), f.x ),
						   lerp( Hash( p + float3( 0, 1, 0 ) ), Hash( p + float3( 1, 1, 0 ) ), f.x ), f.y ),
					 lerp( lerp( Hash( p + float3( 0, 0, 1 ) ), Hash( p + float3( 1, 0, 1 ) ), f.x ),
						   lerp( Hash( p + float3( 0, 1, 1 ) ), Hash( p + float3( 1, 1, 1 ) ), f.x ), f.y ), f.z );
	}

	float4 Raw( SurfaceInput i, float2 screen )
	{
		// The copy may be larger than the view: what lies past the view's edge is not the scene, so looks are kept inside it.
		screen = clamp( screen, 0.001, 0.999 );
		return CloakFrameBuffer.SampleLevel( CloakMirror, screen * i.FrameBufferUvScale, 0 );
	}

	/// What lies behind at a place on the screen. The engine copies only the part of the screen the cloaked models
	/// cover and leaves the rest cleared, and a look near that border is blended with the cleared part. How much of a
	/// look is the scene is told by the copy's alpha where the scene has one (the cleared part has none), else by how
	/// much darker it is than what lies straight behind; the share that isn't the scene is made up from straight behind.
	float3 BehindAt( SurfaceInput i, float2 screen, float4 here )
	{
		float4 seen = Raw( i, screen );
		float share;
		float3 scene;
		if ( here.a > 0.5 )
		{
			share = saturate( seen.a / here.a );
			scene = seen.rgb / max( share, 0.001 );
		}
		else
		{
			float bright = max( here.r, max( here.g, here.b ) );
			share = saturate( max( seen.r, max( seen.g, seen.b ) ) / max( bright * 0.6, 0.0001 ) );
			scene = seen.rgb;
		}
		// Looks mostly outside the copy are not trusted at all: they would carry its edge as a dark seam.
		return lerp( here.rgb, scene, smoothstep( 0.6, 0.95, share ) );
	}

	public void Evaluate( SurfaceInput i, inout SurfaceOutput o )
	{
		// A model drawn fully faded out (a weapon while its user looks through the scope) is not drawn at all.
		if ( i.VertexTint.a < 0.02 || Unseen > 0.5 ) o.Coverage = 0.0;

		float2 uv = i.Uv;
		float3 eye = i.View;
		float3 normal = normalize( i.Normal );
		float facing = dot( eye, normal );
		float facingAbs = abs( facing );
		facing = saturate( facing );

		// The weave: where its cells' relief is flat the cell is open, along their walls it bends the view.
		float2 cells = -( i.Sample( Weave, uv * WeaveRepeats ).xy * 2.0 - 1.0 ) * Weaving * 2.0;
		float open = saturate( saturate( 1.0 - 100.0 * dot( cells, cells ) ) + WeaveOpen );
		float drift = saturate( i.Sample( Noise, uv * 0.5 + i.Time * 0.25 ).x * 2.0 - 1.0 );

		// Fine lines across the screen, every fourth row, that flicker from one moment to the next.
		float flicker = frac( floor( i.Time * 30.0 ) * 0.6180339 );
		float rows = abs( frac( ( i.ScreenPosition.y + flicker * 4.0 ) * 0.25 ) * 2.0 - 1.0 ) * 0.1 + 0.9;
		float2 lines = rows.xx - cells * ( 1.0 - open );

		// What lies behind, moved off along the surface's lean: in metres in the game, inches here.
		float3 lean = -2.0 * facing * normal + eye;
		float3 offset = lean * ( 0.4 * 0.05 * 39.37 ) * Bend * lines.x;

		float split = pow( saturate( Weaving ), 32.0 );
		// What lies straight behind. At the outline a pixel can itself sit on the border of the copy: of it and its four
		// neighbours the one most fully in the copy is taken (by its alpha, or by its brightness where there is none).
		float2 step1 = 1.5 / max( i.ScreenPosition.xy / max( i.ScreenUv, 0.0001 ), 1.0 );
		float4 behind = Raw( i, i.ScreenUv );
		float best = behind.a + max( behind.r, max( behind.g, behind.b ) ) * 0.001;
		float2 around[4] = { float2( step1.x, 0 ), float2( -step1.x, 0 ), float2( 0, step1.y ), float2( 0, -step1.y ) };
		for ( int k = 0; k < 4; k++ )
		{
			float4 near = Raw( i, i.ScreenUv + around[k] );
			float score = near.a + max( near.r, max( near.g, near.b ) ) * 0.001;
			if ( score > best ) { best = score; behind = near; }
		}
		float3 here = behind.rgb;
		float3 colour;
		{
			// Four looks a little apart soften it; when the weave is full they part into its three colours.
			float4 projected = mul( i.WorldToProjection, float4( i.PositionFromOrigin - offset, 0 ) );
			float2 at = projected.xy / projected.w * 0.5 + 0.5;
			at.y = 1.0 - at.y;
			if ( i.Orthographic || i.Skybox ) at = i.ScreenUv;
			float2 pixel = 1.0 / max( i.ScreenPosition.xy / max( i.ScreenUv, 0.0001 ), 1.0 );
			float4 parts = lerp( float4( 0, 0, 0, 0 ), float4( 0.04, 0.03, 0.015, 0.0 ), split );
			float2 soft = lerp( pixel * 1.66, float2( 0, 0 ), split );
			float3 x = BehindAt( i, at + soft, behind );
			float3 y = BehindAt( i, at + float2( parts.y, 0 ) - soft, behind );
			float3 z = BehindAt( i, at + float2( 0, parts.z ) + float2( soft.x, -soft.y ), behind );
			float3 w = BehindAt( i, at - float2( parts.x, 0 ) + float2( -soft.x, soft.y ), behind );
			float3 apart = float3( BehindAt( i, at + float2( parts.x, 0 ), behind ).r, BehindAt( i, at, behind ).g, BehindAt( i, at - float2( parts.x, 0 ), behind ).b );
			colour = lerp( ( x + y + z + w ) * 0.25, apart, saturate( split ) );
		}

		// The faint cold light at the outline, through the open cells, wandering with the slow noise.
		float gradient = lines.y * saturate( 1.0 - facingAbs );
		float3 cold = ( dot( colour, float3( 0.5, 0.5, 0.5 ) / 3.0 ) + Light * 0.5 ) * gradient * lerp( float3( 1, 1, 1 ), float3( 0.2, 0.4, 1.0 ), 0.33 );
		float3 seen = colour + drift * ( open > 0.0 ? 1.0 : 0.0 ) * cold * pow( saturate( 1.0 - facing ), 8.0 ) * 0.25;

		// The game lays this over what is behind at half strength and more where the weave is open.
		float solid = 0.5 + saturate( open ) * Weaving * 0.5;
		float3 final = lerp( here, seen, solid );

		if ( Sparks > 0.0001 )
		{
			// Sparks: noise through the model's space, run through the game's spark colours as time goes on.
			float3 p = ( i.Position - i.Camera ) / 39.37 * SparkSize;
			float n = Noise3( p * 1.5 + normal * 0.5 );
			float timer = i.Time * 0.4 * 0.8;
			float3 runs = float3(
				i.Sample( SparkColors, float2( n + timer + 0.1, 0.5 ) ).x,
				i.Sample( SparkColors, float2( n * 1.53 + timer * 2.0 + 0.4, 0.5 ) ).y,
				i.Sample( SparkColors, float2( n * 1.7 + timer * 1.4 + 0.2, 0.5 ) ).z );
			float bright = dot( runs, float3( 1, 1, 1 ) );
			final += rows * bright * float3( 0.23, 0.2, 1.0 ) * Sparks;
		}

		o.Albedo = 0;
		o.Metalness = 0;
		o.Roughness = 1;
		o.Emission = final;
		o.Unlit = true;
		o.Specular = false;
		o.ScreenReflections = false;
		o.Fog = false;
		o.Transmission = 0;
	}

	// What it draws replaces what was behind it.
	public float4 Composite( float4 shaded, SurfaceOutput m, SurfaceInput i )
	{
		shaded.a = 1.0;
		return shaded;
	}
}
