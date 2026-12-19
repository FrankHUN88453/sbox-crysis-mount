// crytek/surface: what the Crytek mount makes a material of when the engine's stock shaders lack something the
// installed game's material asks for. Its additions are two. One is shading the colour by the colours kept at
// the vertices of the model, which is how the game darkens the creases of a wall or the foot of a rock. The
// other is depth: a picture of how high each point of the surface stands shifts what is seen as the eye moves,
// so that the gaps between planks or stones seem to lie below them. The rest is there so that a material moved
// onto this shader loses nothing it had: being cut out or seen through, repeats and slide of its picture, a
// fine pattern laid over it, and a glow of its own. Some materials also answer light in ways the engine's
// standard lighting has no place for (stretched highlights, light through leaves, soft skin, the nap of cloth);
// those are added light by light in Light below.
// Written for this mount. The sparks below behave as the game's suit draws them; their values come from the
// installed game's material files at run time.
import sbox.surface.v1;

public struct CrytekPaint
{
	public float4 Color : COLOR0;
	public float3 Spot;              // the mesh's own position (object space, before skinning), for patterns that stay on it
}

[Features( FeatureSet.Common ), VertexLayout( VertexLayout.Common ), Stream( Stream.Color )]
public struct CrytekSurface : ISurface
{
	typealias Varyings = CrytekPaint;

	[Group( "Rendering" ), Feature, AlphaTest] bool CutOut;
	[Group( "Rendering" ), Feature, Blend( BlendMode.Alpha )] bool SeeThrough;
	[Group( "Rendering" ), Feature, TwoSided] bool BothSides;
	[Group( "Rendering" ), Feature] bool OwnLight;

	[Group( "Material", 10 ), Opacity, TextureAttribute( "RepresentativeTexture" )] Texture2D Color;
	[Group( "Material", 10 )] Texture2D Normal;
	[Group( "Material", 10 )] Texture2D Roughness;
	[Group( "Material", 10 )] Texture2D Detail;
	[Group( "Material", 10 )] Texture2D Height;
	[Group( "Material", 10 )] Texture2D DetailNormal;
	[Group( "Material", 10, 90 ), Color] float3 TintColor = float3( 1, 1, 1 );
	[Group( "Material", 20 ), Range( 0, 1 )] float Metalness = 0;

	// How much of the shading kept at the vertices is laid on: none at 0, all of it at 1.
	[Group( "Material", 20 ), Range( 0, 1 )] float VertexShade = 1;

	// Where the picture stops counting as solid when it is cut out, and how solid a see-through one is at most.
	[Group( "Rendering", 25 ), Range( 0.01, 0.99 )] float CutAt = 0.5;
	[Group( "Rendering", 25 ), Range( 0, 1 )] float Solidity = 1;

	// The picture's repeats each way, its shift, and how fast it slides.
	[Group( "Laying", 30 )] float2 Repeats = float2( 1, 1 );
	[Group( "Laying", 30 )] float2 Shift = float2( 0, 0 );
	[Group( "Laying", 30 )] float2 Slide = float2( 0, 0 );

	// The fine pattern: how many times it repeats over the picture, and how strongly it shows. None at 0.
	[Group( "Detail", 40 )] float2 DetailRepeats = float2( 1, 1 );
	[Group( "Detail", 40 ), Range( 0, 1 )] float DetailStrength = 0;

	// Fine bumps: a second, small relief repeated many times over the first. How many times, and how strongly. None at 0.
	[Group( "Detail", 40 )] float2 FineBumpRepeats = float2( 1, 1 );
	[Group( "Detail", 40 ), Range( 0, 2 )] float FineBumpStrength = 0;

	// Light of the material's own: its colour, and how strong. None at 0.
	[Group( "Glow", 50 ), Color] float3 GlowColor = float3( 1, 1, 1 );
	[Group( "Glow", 50 ), Range( 0, 8 )] float GlowStrength = 0;

	// A glow that comes and goes in waves running over the surface: how fast, how narrow the bright part of each
	// wave is, and where in its course it starts. Steady at a pace of 0.
	// How much the glow takes the colours of the picture: all at 1, at 0 it is its own colour alone.
	[Group( "Glow", 50 ), Range( 0, 1 )] float GlowOnPicture = 1;
	[Group( "Glow", 50 ), Range( 0, 20 )] float GlowPulse = 0;
	[Group( "Glow", 50 ), Range( 1, 16 )] float GlowPulseSharp = 4;
	[Group( "Glow", 50 )] float GlowPulseStart = 0;

	// Some pictures keep, in their fourth channel, where the surface glows or how smooth it is there, instead of
	// how solid it is. At 1 the glow shines only where that channel says; at 1 the surface is smoothed by it.
	[Group( "Glow", 50 ), Range( 0, 1 )] float GlowByFourth = 0;
	[Group( "Material", 20 ), Range( 0, 1 )] float SmoothByFourth = 0;

	// Sparks: thin lines of light that drift through the body of the model (not along its picture), as the game's
	// powered suit shows them, with the values its material files give. They lie where three waves across the
	// model's own space, averaged, pass through nothing; the relief picture makes them waver, they grow towards the
	// outline, and they show only where the picture's fourth channel lets them. None at a multiplier of 0.
	[Group( "Sparks", 55 ), Color] float3 SparksColor = float3( 1, 1, 1 );
	[Group( "Sparks", 55 ), Range( 0, 32 )] float SparksMultiplier = 0;
	[Group( "Sparks", 55 ), Range( 0, 16 )] float SparksPow = 4;
	[Group( "Sparks", 55 ), Range( 0, 100 )] float SparksPhase = 10;      // waves per metre of the model
	[Group( "Sparks", 55 ), Range( 0, 16 )] float SparksFrequency = 4;    // how fast they drift
	[Group( "Sparks", 55 ), Range( 0, 2 )] float SparksEdgeBase = 0.2;    // how much shows seen straight on
	[Group( "Sparks", 55 ), Range( 0, 4 )] float SparksEdgeGain = 1;      // and how much more at the outline
	[Group( "Sparks", 55 ), Range( 0.5, 8 )] float SparksEdgePower = 2;
	[Group( "Sparks", 55 ), Range( 0, 4 )] float SparksScale = 1;         // the mount's own match of the game's brightness to this engine's

	// How deep the lowest point of the height picture seems to lie, as a share of one repeat of the picture. None at 0.
	[Group( "Depth", 60 ), Range( 0, 0.1 )] float Depth = 0;

	// Plants: how far they lean to and fro, how fast, and how much light passes through them from behind.
	// The lean grows with height above the plant's foot, so a trunk stays planted while its crown moves. None at 0.
	[Group( "Plants", 70 ), Range( 0, 4 )] float Sway = 0;
	[Group( "Plants", 70 ), Range( 0, 4 )] float SwayPace = 1;
	[Group( "Plants", 70 ), Range( 0, 1 )] float LightThrough = 0;

	// Leaves apart from the plant as a whole: how far (in inches) their edges flutter and their branches bob, and how fast.
	// The colours at the vertices say where: red how free a leaf's edge is, green its own time, blue how stiff its branch is.
	[Group( "Plants", 70 ), Range( 0, 4 )] float Flutter = 0;
	[Group( "Plants", 70 ), Range( 0, 8 )] float Bob = 0;
	[Group( "Plants", 70 ), Range( 0, 6 )] float BendPace = 1;

	// The level's wind, set for the whole scene: which way it blows (x, y) and how much stronger than a breeze it is (z, over 1).
	// Unset it is a gentle breeze from the usual quarter.
	[Attribute( "CrysisWind" )] float3 Wind;

	// How much of the shade kept in the fourth value of the vertex colours is laid on the light from all around.
	[Group( "Plants", 70 ), Range( 0, 1 )] float ShadeByFourth = 0;

	// How far off (in inches) the surface has lost its shine altogether. Leaves further off are smaller than a point of
	// the screen, and a glint on one lights the whole point: a far wood would be sprinkled with white. Never at 0.
	[Group( "Plants", 70 ), Range( 0, 20000 )] float ShineEnds = 0;

	// How strongly the surface shines seen straight on, how much more towards its edges, and how close to the edge that starts.
	[Group( "Shine", 80 ), Range( 0, 3 )] float EdgeBase = 1;
	[Group( "Shine", 80 ), Range( 0, 8 )] float EdgeGain = 0;
	[Group( "Shine", 80 ), Range( 0, 8 )] float EdgePower = 4;

	// A highlight drawn out one way, as on brushed metal, woven cloth and hair: how strong, which way and how far
	// (0.5 is round), and how much it is lifted along the strands. None at 0. Needs OwnLight, as do the ones below.
	[Group( "Shine", 80 ), Range( 0, 2 )] float Streak = 0;
	[Group( "Shine", 80 ), Range( 0, 1 )] float StreakShape = 0.5;
	[Group( "Shine", 80 ), Range( -1, 1 )] float StreakLift = 0;

	// Light from behind a leaf: its colour and strength, and how far it is kept for looking towards the light.
	[Group( "Through", 90 )] float3 BehindColor = float3( 0, 0, 0 );
	[Group( "Through", 90 ), Range( 0, 1 )] float BehindFacing = 0.5;

	// Skin: how far light creeps past the edge of shadow, reddened on its way. Cloth: the pale nap at its edges.
	[Group( "Through", 90 ), Range( 0, 1 )] float SkinSoft = 0;
	[Group( "Through", 90 ), Range( 0, 2 )] float Nap = 0;
	[Group( "Through", 90 ), Range( 0.5, 8 )] float NapPower = 3;

	// How strongly the high parts of the height picture shade the low ones from the sun. None at 0.
	[Group( "Depth", 60 ), Range( 0, 1 )] float SelfShade = 0;

	// At 1 the fine pattern and fine bumps show only where the picture's fourth channel says.
	[Group( "Detail", 40 ), Range( 0, 1 )] float DetailByFourth = 0;

	/// The plant moved by the clock, and the mesh's colour made linear once per vertex.
	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		float2 windWay = dot( Wind.xy, Wind.xy ) > 0.0001 ? normalize( Wind.xy ) : float2( 0.8, 0.6 );
		float windStrength = max( 1.0 + Wind.z, 0.0 );

		if ( Flutter + Bob > 0.0001 )
		{
			float own = values.Color.g * 6.2832 + dot( v.ObjectOrigin.xy, float2( 0.031, 0.023 ) );
			float pace = BendPace * ( 0.7 + 0.3 * windStrength );
			float quick = sin( v.Time * pace * 3.1 + own + dot( v.Position.xy, float2( 0.05, 0.07 ) ) );
			float slow = sin( v.Time * pace * 1.1 + own );
			v.Position += v.Normal * quick * values.Color.r * Flutter * windStrength;
			v.Position.z += slow * ( 1.0 - values.Color.b ) * Bob * windStrength;
		}

		values.Color.rgb = SrgbGammaToLinear( values.Color.rgb );
		values.Spot = v.ObjectPosition;

		if ( Sway > 0.0001 )
		{
			// Each plant keeps its own time by where it stands, so a stand of them does not move as one.
			float tall = max( v.Position.z - v.ObjectOrigin.z, 0.0 );
			float turn = dot( v.ObjectOrigin.xy, float2( 0.013, 0.017 ) );
			// Plants lean away from the wind, more the harder it blows, and rock to and fro about that lean.
			float pace = SwayPace * ( 0.7 + 0.3 * windStrength );
			float lean = sin( v.Time * pace + turn ) + 0.5 * sin( v.Time * pace * 0.63 + turn * 1.7 );
			float bent = 0.35 * ( windStrength - 0.5 );
			v.Position.xy += windWay * ( lean + bent ) * tall * tall * 0.00002 * Sway * windStrength;
		}
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float2 uv = i.Uv * Repeats + Shift + Slide * i.Time;

		// Depth: the eye's line is followed down into the surface in a few even steps, until it passes under the
		// height the picture gives there; what is drawn is what lies at that point rather than at the surface.
		if ( Depth > 0.0001 )
		{
			// A picture's second way runs against the second tangent: that is how the models' relief pictures are turned.
			float3 eye = float3( dot( i.View, i.TangentU ), -dot( i.View, i.TangentV ), max( dot( i.View, i.Normal ), 0.25 ) );
			float2 reach = eye.xy / eye.z * Depth;

			const int Steps = 8;
			float2 step = reach / Steps;
			float level = 1.0;
			float2 at = uv;
			for ( int n = 0; n < Steps; n++ )
			{
				float stands = i.Sample( Height, at ).r;
				if ( stands >= level ) break;
				level -= 1.0 / Steps;
				at -= step;
			}

			uv = at;

			float3 sun = -i.SunDirection;
			float rise = dot( sun, i.Normal );
			if ( SelfShade > 0.0001 && rise > 0.05 )
			{
				// From the point seen the sun's line is followed back up; whatever stands above it on the way shades the point.
				float2 toSun = float2( dot( sun, i.TangentU ), -dot( sun, i.TangentV ) ) / max( rise, 0.25 ) * Depth;
				float from = i.Sample( Height, uv ).r;
				float over = 0.0;
				const int Looks = 6;
				for ( int k = 1; k <= Looks; k++ )
				{
					float part = float( k ) / Looks * ( 1.0 - from );
					over = max( over, i.Sample( Height, uv + toSun * part ).r - from - part );
				}
				float shaded = 1.0 - saturate( over * 5.0 ) * SelfShade;
				o.DiffuseScale *= shaded;
				o.SpecularScale *= shaded;
			}
		}

		float4 color = i.Sample( Color, uv );
		float3 bump = i.Sample( Normal, uv ).xyz * 2.0 - 1.0;

		// The fine relief leans the main one a little this way and that; how upright the surface stands is left to the main one.
		float3 fineBump = i.Sample( DetailNormal, uv * FineBumpRepeats ).xyz * 2.0 - 1.0;
		float showsFine = lerp( 1.0, color.a, DetailByFourth );
		bump.xy += fineBump.xy * FineBumpStrength * showsFine;
		float rough = i.Sample( Roughness, uv ).r;

		// The fine pattern is grey where it changes nothing, lighter and darker where it does.
		float3 fine = i.Sample( Detail, uv * DetailRepeats ).rgb;
		float3 base = color.rgb * lerp( float3( 1, 1, 1 ), fine * 2.0, DetailStrength * showsFine );

		// Only how dark the vertex is counts, not its hue: the game uses the other channels for other things.
		float shade = dot( i.Varyings.Color.rgb, float3( 0.333, 0.333, 0.334 ) );

		o.Albedo = base * TintColor * lerp( 1.0, shade, VertexShade ) * i.VertexTint.rgb;

		// A model drawn fully faded out is not drawn at all, as on the engine's own shaders: a weapon is hidden
		// this way while its user looks through the scope.
		if ( i.VertexTint.a < 0.02 ) o.Coverage = 0.0;
		o.Normal = TransformNormal( normalize( bump ), i.Normal, i.TangentU, i.TangentV );
		o.Roughness = lerp( rough, rough * ( 1.0 - color.a * 0.75 ), SmoothByFourth );
		o.Metalness = Metalness;
		o.AmbientOcclusion = lerp( 1.0, i.Varyings.Color.a, ShadeByFourth );
		float edge = 1.0 - saturate( dot( o.Normal, i.View ) );
		o.SpecularScale *= clamp( EdgeBase + EdgeGain * pow( max( edge, 0.0001 ), EdgePower ), 0.0, 3.0 );

		if ( ShineEnds > 0.0001 )
		{
			float gone = saturate( i.ViewDistance / ShineEnds * 1.25 - 0.25 );
			o.Roughness = lerp( o.Roughness, 1.0, gone );
			o.SpecularScale *= 1.0 - gone;
			// The engine keeps some shine at grazing angles however little is asked for, until it is switched off.
			if ( gone >= 1.0 ) o.Specular = false;
		}
		o.Transmission = LightThrough;
		float glows = GlowStrength * lerp( 1.0, color.a, GlowByFourth );
		if ( GlowPulse > 0.0001 )
		{
			// Two waves of different length cross one another, so the bright places wander rather than march.
			float a = sin( i.Time * GlowPulse + GlowPulseStart + ( uv.x * 1.7 + uv.y ) * 61.0 );
			float b = sin( i.Time * GlowPulse * 0.61 + GlowPulseStart * 1.3 - ( uv.x - uv.y * 1.3 ) * 47.0 );
			glows *= pow( saturate( 0.5 + 0.25 * ( a + b ) ), GlowPulseSharp ) * 3.0;
		}
		o.Emission = lerp( float3( 1, 1, 1 ), base, GlowOnPicture ) * GlowColor * glows;

		if ( SparksMultiplier > 0.0001 )
		{
			// The model is in inches here; the game's values count in metres.
			float3 at = i.Varyings.Spot * ( SparksPhase / 39.37 ) - bump * ( SparksPhase * 0.2 ) + i.Time * 0.25 * SparksFrequency;
			float3 waves = sin( at );
			float crossing = 1.0 - abs( dot( waves, float3( 0.3333, 0.3333, 0.3333 ) ) );
			float outline = SparksEdgeBase + SparksEdgeGain * pow( max( 1.0 - saturate( dot( o.Normal, i.View ) ), 0.0001 ), SparksEdgePower );
			o.Emission += pow( max( crossing, 0.0001 ), SparksPow ) * SparksMultiplier * outline * SparksColor * color.a * SparksScale;
		}

		// Cut out: the pass cuts at a line of its own, so the picture's opacity is scaled to bring this material's
		// line onto it. Seen through: as solid as the picture says, and no more than the material allows.
		o.Opacity = 1.0;
		if ( CutOut ) o.Opacity = color.a * i.AlphaReference / max( CutAt, 0.001 );
		if ( SeeThrough ) o.Opacity = color.a * Solidity;
	}

	/// What one light adds beyond the engine's standard lighting.
	public float3 Light( SurfaceOutput o, SurfaceInput<Varyings> i, LightSample light )
	{
		if ( !OwnLight ) return 0;

		float3 reaches = light.Color * light.Attenuation * light.Visibility;
		float faces = dot( o.Normal, light.Direction );
		float looks = saturate( dot( o.Normal, i.View ) );
		float3 adds = 0;
		float3 through = 0;

		if ( Streak > 0.0001 && faces > 0.0 )
		{
			float3 strand = normalize( i.TangentU - o.Normal * dot( i.TangentU, o.Normal ) );
			float3 across = cross( o.Normal, strand );
			float3 middle = normalize( light.Direction + i.View );
			float3 lifted = normalize( o.Normal + strand * StreakLift );

			// An ordinary GGX highlight whose roughness differs along the two ways; its brightness is kept within bounds.
			float drawn = clamp( 1.0 - 2.0 * StreakShape, -0.9, 0.9 );
			float even = max( o.Roughness * o.Roughness, 0.05 );
			float along = even * ( 1.0 - drawn ), wide = even * ( 1.0 + drawn );
			float3 lies = float3( dot( middle, strand ) / along, dot( middle, across ) / wide, dot( middle, lifted ) );
			lies.x -= StreakLift * dot( middle, o.Normal ) / along;
			float spread = dot( lies, lies );
			float bright = min( 0.25 / ( along * wide * spread * spread ), 12.0 );
			float3 gleams = lerp( float3( 0.04, 0.04, 0.04 ), o.Albedo, o.Metalness );
			adds += gleams * bright * faces * Streak * o.SpecularScale;
		}

		if ( any( BehindColor > 0.0 ) )
		{
			float towards = pow( saturate( dot( -i.View, light.Direction ) ), 4.0 );
			// A leaf lit from behind lies in its own shadow, which would put all of this out; a share gets through regardless.
			float passes = max( light.Visibility, light.Sun ? 0.4 : 0.0 );
			through = light.Color * light.Attenuation * passes * o.Albedo * BehindColor * saturate( -faces ) * lerp( 1.0, towards, BehindFacing );
		}

		if ( SkinSoft > 0.0001 )
		{
			float creeps = max( saturate( ( faces + 0.45 ) / 1.45 ) - saturate( faces ), 0.0 );
			adds += o.Albedo * float3( 1.0, 0.28, 0.14 ) * creeps * SkinSoft;
		}

		if ( Nap > 0.0001 )
			adds += o.Albedo * pow( max( 1.0 - looks, 0.0001 ), NapPower ) * saturate( faces * 0.6 + 0.4 ) * Nap;

		return adds * reaches + through;
	}
}
