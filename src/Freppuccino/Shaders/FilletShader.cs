namespace Freppuccino.Shaders;

static class FilletShader
{
    public const string Source = """
        float filletRadius(vec3 q, vec4 spec, vec4 region)
        {
            if (region.w <= 0.0) return spec.x;
            vec3 v = abs(q - region.xyz);
            float dist = spec.z == 2.0 ? max(v.x, max(v.y, v.z)) : length(v);
            return spec.x * smoothstep(0.0, max(spec.w, 1e-9), region.w - dist);
        }
        float filletRound(float a, float b, float r)
        {
            return min(max(a, b), -r) + length(max(vec2(a,b) + r, 0.0));
        }
        float filletBox(vec3 q, vec3 h, int start, int stop)
        {
            ivec3 side = ivec3(greaterThan(q, vec3(0.0)));
            ivec3 bits = ivec3(1) << (ivec3(0,4,8) + side.yzx + 2 * side.zxy);
            vec3 radii = vec3(0.0);
            for (int i = start; i < stop; i += 2)
            {
                vec4 spec = sceneRow(i);
                float r = filletRadius(q, spec, sceneRow(i+1));
                radii = max(radii, vec3(notEqual(bits & ivec3(int(spec.y)), ivec3(0))) * r);
            }
            radii = min(radii, min(h.yzx, h.zxy));
            vec3 a = abs(q) - h;
            float corner = min(radii.x, min(radii.y, radii.z));
            float d = sdBox(q, h - corner) - corner;
            d = max(d, filletRound(a.y, a.z, radii.x));
            d = max(d, filletRound(a.z, a.x, radii.y));
            return max(d, filletRound(a.x, a.y, radii.z));
        }
        float filletCap(vec3 q, float side, int start, int stop)
        {
            int bit = side > 0.0 ? 2 : 1;
            float r = 0.0;
            for (int i = start; i < stop;)
            {
                vec4 spec = sceneRow(i);
                if ((int(spec.y) & bit) != 0) r = max(r, filletRadius(q, spec, sceneRow(i+1)));
                i += 2 + 3 * (int(spec.y) >> 2);
            }
            return r;
        }
        float filletRim(vec3 q, float h, float bottom, float top, float d, int start, int stop)
        {
            float side = q.y > 0.0 ? 1.0 : -1.0;
            float rim = side > 0.0 ? top : bottom;
            float slope = side * (top - bottom) / (2.0 * h);
            float hyp = sqrt(1.0 + slope * slope);
            float off = hyp + slope;
            float r = min(filletCap(q, side, start, stop), min(h / (1.0 + max(0.0, slope / hyp)), rim / off));
            vec2 p = vec2(length(q.xz) - rim + r * off, side * q.y - h + r);
            return r > 0.0 && p.x > 0.0 && p.y > -slope * p.x ? max(d, length(p) - r) : d;
        }
        float filletLocal(vec3 q, float d, int start, int stop)
        {
            float cut = 0.0, fill = 0.0;
            for (int i = start; i < stop;)
            {
                vec4 spec = sceneRow(i);
                float r = filletRadius(q, spec, sceneRow(i+1));
                int last = i + 2 + 3 * (int(spec.y) >> 2);
                i += 2;
                if (r <= 0.0 || abs(d) >= 3.0 * r) { i = last; continue; }
                float best = 1e30, delta = 0.0;
                [[dont_unroll]] for (; i < last; i += 3)
                {
                    vec4 a = sceneRow(i);
                    if (a.w < 0.0)
                    {
                        vec4 hi = sceneRow(i+1);
                        vec3 gap = max(vec3(0.0), max(a.xyz - q, q - hi.xyz));
                        float limit = hi.w * r;
                        if (dot(gap, gap) >= min(best, limit * limit)) i += -int(a.w) - 3;
                        continue;
                    }
                    vec3 axis = sceneRow(i+1).xyz;
                    vec4 bis = sceneRow(i+2);
                    vec3 v = q - a.xyz;
                    float along = dot(v, axis);
                    vec3 diff = v - axis * clamp(along, 0.0, a.w);
                    float dist = dot(diff,diff);
                    if (dist >= best) continue;
                    best = dist;
                    delta = 0.0;
                    float c = abs(bis.w), s = sqrt(max(0.0, 1.0 - c*c));
                    float reach = r / c;
                    if (dist >= 4.0 * reach * reach) continue;
                    float b = dot(v,bis.xyz), t = abs(dot(v,cross(axis,bis.xyz)));
                    float u = b + reach;
                    if (u * s <= t * c) continue;
                    float over = max(-along, along - a.w);
                    float weight = smoothstep(0.0, 1.0, 2.0 - sqrt(dist)/reach)
                                 * smoothstep(0.0, 1.0, 1.0 - over/r) * smoothstep(0.0, 1.0, 3.0 - abs(d)/r);
                    float arc = length(vec2(u,t)) - r;
                    float side = sign(bis.w);
                    delta = side * weight * max(0.0, arc - max(side * d, b*c + t*s));
                }
                cut = max(cut, delta);
                fill = min(fill, delta);
            }
            return d + cut + fill;
        }
        float filletJoin(vec3 q, float a, float b, int start, int stop)
        {
            float r = 0.0;
            for (int i = start; i < stop; i += 2)
                r = max(r, filletRadius(q, sceneRow(i), sceneRow(i+1)));
            return r <= 0.0 ? max(a,b) : max(max(a,b), min(r, filletRound(a,b,r)));
        }
        """;
}
