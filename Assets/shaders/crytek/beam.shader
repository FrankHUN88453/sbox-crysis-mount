// crytek/beam: a beam of light made of a mesh, as the game's TemplBeamProc shader draws it (Shaders/HWScripts/CryFX/
// TemplBeamProc.cfx in the installed game): the mesh is stretched along its length to the beam's length and widened from
// its start radius to its end radius; its colour runs from the start colour to the end colour; it is brightest where it
// is seen side on, fades where it meets what stands in it, and adds its light to what lies behind it.
// The values (length, radii, colours, multiplier, view dependency, softness) are read from the game's material files at
// run time.
import sbox.surface.v1;

public struct CrytekBeamAlong
{
	public float Along : TEXCOORD6;   // 0 at the beam's start, 1 at its end
}

[NoDepthWrite, Translucent, ShaderFlag( "translucent" ), ShaderFlag( "DoNotCastShadows" )]
public struct CrytekBeam : ISurface
{
	typealias Varyings = CrytekBeamAlong;

	[Feature, Blend( BlendMode.Additive )] bool Glow;

	[Group( "Beam", 10 )] Texture2D Color;
	[Group( "Beam", 20 ), Color] float3 MaterialColor = 1;
	[Group( "Beam", 20 ), Color] float3 StartColor = 1;
	[Group( "Beam", 20 ), Color] float3 EndColor = 0;
	[Group( "Beam", 30 ), Range( 0, 32 )] float FinalMultiplier = 1;
	[Group( "Beam", 30 ), Range( 0, 10 )] float ViewDependency = 2;
	[Group( "Beam", 30 ), Range( 0, 10 )] float SoftIntersection = 1;

	// The mesh as made (its length along the game's x and its width) and the beam it is drawn as, in the game's metres.
	[Group( "Shape", 40 ), Range( 0.01, 100 )] float BeamLength = 10;
	[Group( "Shape", 40 ), Range( 0.01, 100 )] float OrigLength = 10;
	[Group( "Shape", 40 ), Range( 0.01, 100 )] float OrigWidth = 1;
	[Group( "Shape", 40 ), Range( 0, 100 )] float StartRadius = 1;
	[Group( "Shape", 40 ), Range( 0, 100 )] float EndRadius = 2;
	// Units of the scene to a metre of the game's, and whether the beam is shaped at all (muzzle flashes are not).
	[Group( "Shape", 50 ), Range( 1, 100 )] float UnitScale = 39.37;
	[Group( "Shape", 50 ), Range( 0, 1 )] float Shaped = 1;

	// The mount's own match of the game's brightness range to this engine's.
	[Group( "Beam", 60 ), Range( 0, 8 )] float BrightnessScale = 1;

	// The game's beams lie along its x axis, which is the scene's -y in the mount's models; across it are the scene's x and z.
	public float3 Displace( VertexSurfaceInput v )
	{
		if ( Shaped < 0.5 ) return v.Position;
		float3 p = v.Position;
		float along = ( -p.y / UnitScale ) / max( OrigLength, 0.001 );
		float radius = lerp( StartRadius, EndRadius, along ) / max( OrigWidth, 0.001 );
		return float3( p.x * radius, -along * BeamLength * UnitScale, p.z * radius );
	}

	public void Vertex( inout WorldVertexInput v, inout Varyings values )
	{
		values.Along = Shaped < 0.5 ? 0.0 : saturate( ( -v.ObjectPosition.y / UnitScale ) / max( BeamLength, 0.001 ) );
	}

	public void Evaluate( SurfaceInput<Varyings> i, inout SurfaceOutput o )
	{
		float along = i.Varyings.Along;
		float3 colour = Shaped < 0.5 ? float3( 1, 1, 1 ) : StartColor * saturate( 1.0 - along ) + EndColor * along;

		// Brightest seen side on: the square of how squarely the surface faces the eye, as the game has it.
		float facing = dot( normalize( i.View ), normalize( i.Normal ) );
		float seen = saturate( facing * facing * ViewDependency );

		// Faded where it meets the scene standing in it, and right in front of the eye, over the game's metre.
		// The scene's position here is counted from the view's origin, as is the distance to this point.
		float behind = length( i.ScenePosition ) - i.ViewDistance;
		float soft = saturate( SoftIntersection * behind / UnitScale );
		soft = min( soft, saturate( SoftIntersection * ( i.ViewDistance / UnitScale - 0.1 ) ) );

		float4 picture = i.Sample( Color, i.Uv );
		float3 light = picture.rgb * colour * MaterialColor * FinalMultiplier * seen * soft * BrightnessScale;

		o.Albedo = 0;
		o.Metalness = 0;
		o.Roughness = 1;
		o.Emission = light;
		o.Unlit = true;
		o.Specular = false;
		o.ScreenReflections = false;
		o.Fog = true;
		o.Transmission = 0;
		o.Opacity = 1;
	}

	public float4 Composite( float4 shaded, SurfaceOutput m, SurfaceInput<Varyings> i )
	{
		return float4( m.Emission, 1 );
	}
}
