in vec3 vNormal;
in vec2 vOceanSlope;
in vec3 vPosition;
in vec2 vTexCoord;
in vec4 vColor;
in vec2 vLightmapTexCoord;
in vec4 vOceanSurface;

#include "material-alpha.glsl"
#define IW4_OPENGL
#include "ocean-surface.cginc"

uniform sampler2D uTexture;
uniform vec3 uColorTint;
uniform sampler2D uMaterialNormalMap;
uniform sampler2D uMaterialSpecularMap;
uniform sampler2D uMaterialDetailMap;
uniform bool uHasMaterialNormalMap;
uniform bool uHasMaterialSpecularMap;
uniform bool uHasMaterialDetailMap;
uniform vec2 uMaterialDetailScale;
uniform sampler2D uCompiledDiffuseLightmap;
uniform sampler2D uCompiledSunVisibility;
uniform int uCompiledLightmapMode;
uniform vec3 uCompiledSunDirection;
uniform vec3 uCompiledSunColorLinear;
uniform int uCompiledPrimaryType;
uniform vec4 uCompiledLocalPositionRadius;
uniform vec3 uCompiledLocalColorLinear;
uniform vec4 uCompiledSpotDirectionOuterCos;
uniform vec2 uCompiledSpotInnerCosExponent;
uniform bool uTextured;
uniform bool uLit;
uniform bool uPremultiplyAlpha;
uniform bool uIgnoreVertexColor;
uniform bool uWaterPreview;
uniform vec3 uEye;
uniform sampler2D uWaterHeight;
#ifdef GL_ES
precision highp samplerCube;
#endif
uniform samplerCube uWaterReflection;
uniform bool uHasWaterReflection;
uniform vec4 uEnvMapParms;
uniform bool uLinearCapture;
uniform vec4 uWaterColor;
uniform sampler2D uOceanFoam;
uniform vec4 uOceanShape;
uniform float uOceanTime;
uniform bool uCubicClip;
uniform vec3 uCubicClipCenter;
uniform float uCubicClipDistance;
uniform bool uFogEnabled;
uniform vec3 uFogColor;
uniform float uFogStart;
uniform float uFogDensity;
uniform float uFogMaxOpacity;
uniform int uLightCount;
uniform sampler2D uLightData;
uniform sampler2D uPrimaryFalloff;
uniform sampler2D uShadowAtlas;
uniform ivec2 uShadowGrid;
uniform int uShadowTileSize;
uniform bool uSunEnabled;
uniform vec3 uSunDirection;
uniform vec3 uSunColor;
uniform mat4 uSunViewProjection;
uniform sampler2D uSunShadow;
uniform float uSunAmbientScale;

out vec4 fragmentColor;

vec3 previewFog(vec3 color)
{
    if (!uFogEnabled) return color;
    float distancePastStart = max(length(vPosition - uEye) - uFogStart, 0.0);
    // Native fog clamps transmission to 1 - maxOpacity (it does not scale density).
    float fog = min(1.0 - exp(-distancePastStart * uFogDensity), uFogMaxOpacity);
    return mix(color, uFogColor, fog);
}

float shadowAxisWeight(int offset, float phase)
{
    // Bilinearly blend neighboring 3x3 PCF results using their shared 4x4
    // footprint. Only the entering and leaving edge taps change weight.
    return offset == -1 ? 1.0 - phase : offset == 2 ? phase : 1.0;
}

float sunVisibility(vec3 coordinate, vec2 depthGradient)
{
    // The map encloses casters, not every receiver. Outside its XY footprint
    // or in front of its nearest depth, no caster can block the sun.
    if (any(lessThan(coordinate.xy, vec2(0.0))) || any(greaterThan(coordinate.xy, vec2(1.0))) ||
        coordinate.z <= 0.0)
        return 1.0;
    ivec2 size = textureSize(uSunShadow, 0);
    vec2 samplePosition = coordinate.xy * vec2(size) - 0.5;
    ivec2 pixel = ivec2(floor(samplePosition));
    vec2 phase = fract(samplePosition);
    float reference = coordinate.z - 0.00001;
    float visible = 0.0;
    for (int y = -1; y <= 2; y++)
    for (int x = -1; x <= 2; x++)
    {
        ivec2 tapPixel = pixel + ivec2(x, y);
        float weight = shadowAxisWeight(x, phase.x) * shadowAxisWeight(y, phase.y);
        ivec2 samplePixel = clamp(tapPixel, ivec2(0), size - ivec2(1));
        // Compare at this tap's position on the receiving triangle, not the center pixel's depth.
        vec2 offset = (vec2(samplePixel) + 0.5) / vec2(size) - coordinate.xy;
        float receiverDepth = reference + dot(depthGradient, offset);
        float casterDepth = texelFetch(uSunShadow, samplePixel, 0).r;
        visible += (casterDepth >= 1.0 || receiverDepth <= casterDepth ? 1.0 : 0.0) * weight;
    }
    return visible / 9.0;
}

float shadowVisibility(int lightIndex, vec3 fromLight, float radius, float diffuse, vec3 receiverPlane)
{
    // Cube-view ordering and orientation match SceneShadows.ViewProjection.
    vec3 magnitude = abs(fromLight);
    vec2 coordinate;
    float major;
    int face;
    if (magnitude.x >= magnitude.y && magnitude.x >= magnitude.z)
    {
        major = magnitude.x;
        face = fromLight.x >= 0.0 ? 0 : 1;
        coordinate = vec2(fromLight.x >= 0.0 ? -fromLight.z : fromLight.z, -fromLight.y);
    }
    else if (magnitude.y >= magnitude.z)
    {
        major = magnitude.y;
        face = fromLight.y >= 0.0 ? 2 : 3;
        coordinate = vec2(fromLight.x, fromLight.y >= 0.0 ? fromLight.z : -fromLight.z);
    }
    else
    {
        major = magnitude.z;
        face = fromLight.z >= 0.0 ? 4 : 5;
        coordinate = vec2(fromLight.z >= 0.0 ? fromLight.x : -fromLight.x, -fromLight.y);
    }
    vec2 uv = coordinate / max(major, 0.000001) * 0.5 + 0.5;
    int tile = lightIndex * 6 + face;
    ivec2 first = ivec2(tile % uShadowGrid.x, tile / uShadowGrid.x) * uShadowTileSize;
    ivec2 last = first + ivec2(uShadowTileSize - 1);
    vec2 samplePosition = vec2(first) + uv * float(uShadowTileSize) - 0.5;
    ivec2 pixel = ivec2(floor(samplePosition));
    vec2 phase = fract(samplePosition);
    float radialDepth = length(fromLight) / radius;
    float bias = max(0.0005, 0.002 * (1.0 - diffuse));
    float planeDistance = dot(receiverPlane, fromLight);
    float visible = 0.0;
    for (int y = -1; y <= 2; y++)
    for (int x = -1; x <= 2; x++)
    {
        // Clamp PCF taps to this face so adjacent lights cannot bleed together.
        ivec2 tapPixel = pixel + ivec2(x, y);
        float weight = shadowAxisWeight(x, phase.x) * shadowAxisWeight(y, phase.y);
        ivec2 samplePixel = clamp(tapPixel, first, last);
        vec2 tap = (vec2(samplePixel - first) + 0.5) / float(uShadowTileSize) * 2.0 - 1.0;
        vec3 ray;
        if (face == 0) ray = vec3(1.0, -tap.y, -tap.x);
        else if (face == 1) ray = vec3(-1.0, -tap.y, tap.x);
        else if (face == 2) ray = vec3(tap.x, 1.0, tap.y);
        else if (face == 3) ray = vec3(tap.x, -1.0, -tap.y);
        else if (face == 4) ray = vec3(tap.x, -tap.y, 1.0);
        else ray = vec3(-tap.x, -tap.y, -1.0);
        // Radial depth is nonlinear in cube UV. Intersect this tap's ray with
        // the receiving triangle to compare the same world position as the atlas.
        float denominator = dot(receiverPlane, ray);
        float receiverDepth = radialDepth;
        if (abs(denominator) > 1e-20 && planeDistance / denominator > 0.0)
            receiverDepth = planeDistance / denominator * length(ray) / radius;
        visible += (receiverDepth - bias <= texelFetch(uShadowAtlas, samplePixel, 0).r ? 1.0 : 0.0) * weight;
    }
    return visible / 9.0;
}

float waterHeight(vec2 uv)
{
    return texture(uWaterHeight, uv).r + 0.60009766 * texture(uWaterHeight, uv * 3.7).r
        + 0.36010742 * texture(uWaterHeight, uv * 13.69).r;
}

vec3 materialNormal()
{
    vec3 geometric = normalize(vNormal);
    if (!gl_FrontFacing) geometric = -geometric;
    if (!uHasMaterialNormalMap) return geometric;
    // Match the existing IW4.Render.OpenGl editor preview's DXT5nm-style AG
    // decode. The recovered PS3 fragment program's composition is unavailable.
    vec4 encoded = texture(uMaterialNormalMap, vTexCoord);
    vec2 xy = vec2(encoded.a, encoded.g) * 2.0 - 1.0;
    if (uHasMaterialDetailMap)
    {
        vec4 detail = texture(uMaterialDetailMap, vTexCoord * uMaterialDetailScale);
        xy += vec2(detail.a, detail.g) * 2.0 - 1.0;
    }
    vec3 mapped = normalize(vec3(xy, sqrt(max(1.0 - dot(xy, xy), 0.0))));
    vec3 dp1 = dFdx(vPosition), dp2 = dFdy(vPosition);
    vec2 duv1 = dFdx(vTexCoord), duv2 = dFdy(vTexCoord);
    vec3 dp2Perp = cross(dp2, geometric), dp1Perp = cross(geometric, dp1);
    vec3 tangent = dp2Perp * duv1.x + dp1Perp * duv2.x;
    vec3 bitangent = dp2Perp * duv1.y + dp1Perp * duv2.y;
    float maximumLength = max(dot(tangent, tangent), dot(bitangent, bitangent));
    if (maximumLength <= 0.00000001) return geometric;
    float inverseLength = inversesqrt(maximumLength);
    return normalize(tangent * (mapped.x * inverseLength) +
        bitangent * (mapped.y * inverseLength) + geometric * mapped.z);
}

void main()
{
    // Lit draws calculate derivatives before any discard or divergent lighting branch.
    vec3 sunCoordinate = vec3(0.0);
    vec2 sunDepthGradient = vec2(0.0);
    vec3 localReceiverPlane = vec3(0.0);
    if (uLit && !uWaterPreview)
    {
        sunCoordinate = (uSunViewProjection * vec4(vPosition, 1.0)).xyz * 0.5 + 0.5;
        vec3 receiverPlane = cross(dFdx(sunCoordinate), dFdy(sunCoordinate));
        sunDepthGradient = abs(receiverPlane.z) > 1e-20
            ? -receiverPlane.xy / receiverPlane.z : vec2(0.0);
        localReceiverPlane = cross(dFdx(vPosition), dFdy(vPosition));
    }
    // Alpha and cubic clipping may discard neighboring fragments; resolve the
    // tangent frame while derivatives are still defined for the whole quad.
    vec3 previewNormal = !uWaterPreview && (uLit || uCompiledLightmapMode == 3) ? materialNormal() : vec3(0.0);
    if (uCubicClip && any(greaterThan(abs(vPosition - uCubicClipCenter), vec3(uCubicClipDistance))))
        discard;
    vec4 surface = uTextured && uIgnoreVertexColor ? vec4(1.0) : vColor;
    if (uWaterPreview)
    {
        // Recovered PS3 water_l_nosun: scalar waves, three octaves, forward
        // differences in world XY, Fresnel and an encoded reflection probe.
        vec3 fromEye = vPosition - uEye;
        vec3 view = fromEye / max(length(fromEye), 1e-20);
        vec2 q = vTexCoord + view.xy * (0.5 - texture(uWaterHeight, vTexCoord * 0.5).r) * 0.0234375;
        float center = waterHeight(q);
        float detailScale = uOceanShape.z > 0.0 ? 4.0 : 1.0;
        vec3 normal = normalize(vec3((waterHeight(q + vec2(0.00390625, 0.0)) - center) * detailScale - vOceanSlope.x,
            (waterHeight(q + vec2(0.0, 0.00390625)) - center) * detailScale - vOceanSlope.y, 1.0));
        float side = gl_FrontFacing ? 1.0 : -1.0;
        normal *= side;
        vec3 direction = reflect(view, normal);
        direction.z = abs(direction.z) * side;
        vec3 reflected = uHasWaterReflection ? texture(uWaterReflection, direction).rgb : vec3(0.0);
        float facing = clamp(1.0 - abs(dot(view, normal)), 0.0, 1.0);
        float fresnel = clamp(uEnvMapParms.x + (uEnvMapParms.y - uEnvMapParms.x) * pow(facing, uEnvMapParms.z), 0.0, 1.0);
        if (uOceanShape.z > 0.0)
        {
            float first = texture(uOceanFoam, OceanFoamCoordinate(vOceanSurface.xy, uOceanTime, uOceanShape.xy)).a;
            float second = texture(uOceanFoam, OceanFoamCoordinate2(vOceanSurface.xy, uOceanTime, uOceanShape.xy)).a;
            float foam = gl_FrontFacing ? OceanFoam(vOceanSurface.z, vOceanSurface.w, first, second) : 0.0;
            vec3 color = OceanSurfaceColor(uWaterColor.rgb, reflected * reflected, fresnel, vOceanSurface.z, foam);
            if (uSunEnabled && gl_FrontFacing)
            {
                vec3 halfVector = normalize(uSunDirection - view);
                float specular = pow(clamp(dot(normal, halfVector), 0.0, 1.0), 96.0) * (1.0 - foam);
                color += uSunColor * specular * 0.45;
            }
            float opacity = gl_FrontFacing ? OceanCoverage(vOceanSurface.z, foam) : 1.0;
            if (opacity < 0.0039215686) discard;
            color = sqrt(clamp(color, 0.0, 1.0));
            applyMaterialAlpha(opacity);
            color = previewFog(color);
            fragmentColor = vec4(uPremultiplyAlpha ? color * opacity : color, opacity);
            return;
        }
        vec3 linearColor = mix(abs(normal.z) * uWaterColor.rgb, reflected * reflected, fresnel);
        // Flat water retains its static contact fade and native shading.
        float distanceToShore = clamp(vColor.a, 0.0, 1.0);
        float shore = 1.0 - smoothstep(0.0, 1.0, distanceToShore);
        float breakup = clamp((abs(normal.x) + abs(normal.y)) * 8.0 + 0.15, 0.0, 1.0);
        float foam = gl_FrontFacing ? shore * shore * breakup * 0.65 : 0.0;
        linearColor = mix(linearColor, vec3(0.72, 0.8, 0.78), foam);
        float opacity = gl_FrontFacing ? smoothstep(0.0, 1.0, distanceToShore) : 1.0;
        opacity += foam * (1.0 - opacity);
        // The native shader writes linear RGB with gammaWrite enabled. Match the
        // editor's squared-radiance capture domain; exact RSX display transfer is unverified.
        vec3 waterColor = sqrt(clamp(linearColor, 0.0, 1.0));
        applyMaterialAlpha(opacity);
        waterColor = previewFog(waterColor);
        fragmentColor = vec4(uPremultiplyAlpha ? waterColor * opacity : waterColor, opacity);
        return;
    }
    else if (uTextured)
        surface *= texture(uTexture, vTexCoord);
    // Generic editor tint preview; this does not execute the native material technique.
    surface.rgb *= uColorTint;
    applyMaterialAlpha(surface.a);
    vec3 color = uLinearCapture ? surface.rgb * surface.rgb : surface.rgb;
    vec3 normal = previewNormal;
    if (uLit)
    {
        vec3 viewDirection = uHasMaterialSpecularMap ? normalize(uEye - vPosition) : vec3(0.0);
        float specularMap = uHasMaterialSpecularMap ? texture(uMaterialSpecularMap, vTexCoord).r : 0.0;
        vec3 specularLighting = vec3(0.0);
        vec3 illumination = vec3(0.25 * uSunAmbientScale);
        if (uSunEnabled)
        {
            float diffuse = max(dot(normal, uSunDirection), 0.0);
            if (diffuse > 0.0)
            {
                float visibility = sunVisibility(sunCoordinate, sunDepthGradient);
                illumination += uSunColor * diffuse * visibility;
                // Broad editor highlight; the native exponent is not recovered.
                if (uHasMaterialSpecularMap)
                {
                    vec3 halfDirection = normalize(uSunDirection + viewDirection);
                    specularLighting += uSunColor * pow(max(dot(normal, halfDirection), 0.0), 32.0) * visibility;
                }
            }
        }
        for (int i = 0; i < uLightCount; i++)
        {
            vec4 lightPositionRadius = texelFetch(uLightData, ivec2(0, i), 0);
            vec4 lightColorExponent = texelFetch(uLightData, ivec2(1, i), 0);
            vec3 toLight = lightPositionRadius.xyz - vPosition;
            float distanceToLight = length(toLight);
            vec3 innerAngleSpotPrimary = texelFetch(uLightData, ivec2(3, i), 0).xyz;
            float attenuation = max(1.0 - distanceToLight / lightPositionRadius.w, 0.0);
            if (innerAngleSpotPrimary.z > 0.5)
            {
                float falloff = texture(uPrimaryFalloff,
                    vec2(clamp(distanceToLight / lightPositionRadius.w, 0.0, 1.0), 0.5)).r;
                attenuation = falloff * falloff;
            }
            if (attenuation <= 0.0)
                continue;
            vec4 directionOuterAngle = texelFetch(uLightData, ivec2(2, i), 0);
            if (innerAngleSpotPrimary.y > 0.5)
            {
                float facing = dot(directionOuterAngle.xyz,
                    -toLight / max(distanceToLight, 0.0001));
                if (innerAngleSpotPrimary.z > 0.5)
                {
                    float cone = clamp((facing - directionOuterAngle.w) /
                        (innerAngleSpotPrimary.x - directionOuterAngle.w), 0.0, 1.0);
                    if (cone <= 0.0)
                        continue;
                    attenuation *= pow(cone, lightColorExponent.w);
                }
                else
                {
                    float angle = acos(clamp(facing, -1.0, 1.0));
                    if (angle >= directionOuterAngle.w)
                        continue;
                    if (lightColorExponent.w > 0.0)
                        attenuation *= pow(clamp((directionOuterAngle.w - angle) /
                            (directionOuterAngle.w - innerAngleSpotPrimary.x), 0.0, 1.0), lightColorExponent.w);
                }
            }
            float diffuse = max(dot(normal, toLight / max(distanceToLight, 0.0001)), 0.0);
            if (diffuse <= 0.0)
                continue;
            float visibility = shadowVisibility(i, -toLight, lightPositionRadius.w, diffuse, localReceiverPlane);
            illumination += lightColorExponent.rgb * attenuation * diffuse * visibility;
            if (uHasMaterialSpecularMap)
            {
                vec3 halfDirection = normalize(toLight / max(distanceToLight, 0.0001) + viewDirection);
                specularLighting += lightColorExponent.rgb * attenuation *
                    pow(max(dot(normal, halfDirection), 0.0), 32.0) * visibility;
            }
        }
        color *= illumination;
        if (uHasMaterialSpecularMap) color += specularMap * specularLighting;
    }
    if (uCompiledLightmapMode == 3)
    {
        vec3 diffuse = texture(uCompiledDiffuseLightmap, vLightmapTexCoord).rgb;
        float visibility = texture(uCompiledSunVisibility, vLightmapTexCoord).r;
        vec3 direct = vec3(0.0);
        if (uCompiledPrimaryType == 1)
        {
            float incidence = max(dot(normal, uCompiledSunDirection), 0.0);
            direct = uCompiledSunColorLinear * incidence;
        }
        else if (uCompiledPrimaryType == 2 || uCompiledPrimaryType == 3)
        {
            vec3 toLight = uCompiledLocalPositionRadius.xyz - vPosition;
            float distanceToLight = length(toLight);
            if (distanceToLight < uCompiledLocalPositionRadius.w)
            {
                vec3 toLightDirection = toLight / max(distanceToLight, 0.0001);
                float incidence = max(dot(normal, toLightDirection), 0.0);
                float falloff = texture(uPrimaryFalloff,
                    vec2(clamp(distanceToLight / uCompiledLocalPositionRadius.w, 0.0, 1.0), 0.5)).r;
                float cone = 1.0;
                if (uCompiledPrimaryType == 3)
                {
                    float cosine = dot(toLightDirection, uCompiledSpotDirectionOuterCos.xyz);
                    float factor = clamp((cosine - uCompiledSpotDirectionOuterCos.w) /
                        (uCompiledSpotInnerCosExponent.x - uCompiledSpotDirectionOuterCos.w), 0.0, 1.0);
                    cone = factor > 0.0 ? pow(factor, uCompiledSpotInnerCosExponent.y) : 0.0;
                }
                direct = uCompiledLocalColorLinear * (incidence * falloff * falloff * cone);
            }
        }
        color *= sqrt(diffuse * diffuse + direct * visibility);
    }
    else if (uCompiledLightmapMode == 1)
        color *= texture(uCompiledDiffuseLightmap, vLightmapTexCoord).rgb;
    else if (uCompiledLightmapMode == 2)
        color = mix(color, vec3(1.0, 0.0, 1.0), 0.35);
    color = previewFog(color);
    fragmentColor = vec4(uPremultiplyAlpha ? color * surface.a : color, surface.a);
}
