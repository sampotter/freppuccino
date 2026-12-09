#version 450
#extension GL_EXT_control_flow_attributes : require
layout(set = 0, binding = 1) uniform sampler2D sceneData;
layout(location = 0) in vec2 vNdc;
layout(location = 0) out vec4 outColor;
layout(location = 1) out vec4 outPos;
layout(location = 2) out vec4 outNrm;
#define GB(pos, nrm) outPos = pos; outNrm = nrm;
layout(std140, set = 0, binding = 0) uniform Frame
{
    vec4 camPos;     // xyz eye; w = 1 perspective, 0 parallel
    vec4 camX;       // xyz unit right
    vec4 camY;       // xyz unit up
    vec4 camZ;       // xyz unit view direction; w = near
    vec4 frustum;    // left, right, bottom, top (camera coords, at near)
    vec4 params;     // x = silhouette inset (screen px), y = eps per unit t, z = eps const, w unused
    vec4 bound;      // xyz center, w radius: sphere enclosing the (warped) scene + smooth-union growth; w <= 0 = empty
    vec4 zebraCfg;   // FZebra on unions: x = stripe count (0 = off), y = 1 vertical / 0 horizontal, z/w = colors (0xRRGGBB)
    vec4 selColor;   // rgb selection color, w = selection band width (screen px)
    // prims, then prim colors (packed 0xRRGGBB floats, 4 per row), then warp rows (see opTwist/opBend/opRepeat),
    // then node blend k's (4 per row)
    // sphere: 1 row  (xyz center, w radius s)
    // ellipsoid: 3 rows (xyz origin, w r.x), (xyz unit X axis, w r.y), (xyz unit Y axis, w r.z); Z = X × Y
    // others: 4 rows (xyz origin, w P.x), (xyz A⁻¹ row 0, w P.y), (xyz A⁻¹ row 1, w P.z), (xyz A⁻¹ row 2, w σ_min(A))
    //   box b = P; torus t = P.xy; cylinder h, r; cone h, r1, r2; pyramid h, s; function b = P (clip box)
    // function: + ceil((1 + params) / 4) rows: L, then param values (declaration order), packed xyzw
    vec4 data[11];
} u;

const vec3 GREY = vec3(0.78);

// IQ quadratic smooth min/max; k = blend distance, 0 = hard.
float smin(float a, float b, float k)
{
    if (k <= 0.0) return min(a, b);
    float h = max(k - abs(a - b), 0.0) / k;
    return min(a, b) - h * h * k * 0.25;
}
float smax(float a, float b, float k) { return -smin(-a, -b, k); }
float dot2(vec2 v) { return dot(v, v); }
// IQ, https://iquilezles.org/articles/distfunctions/ (all in local space, Y-up)
float sdBox(vec3 p, vec3 b)
{
    vec3 q = abs(p) - b;
    return length(max(q, 0.0)) + min(max(q.x, max(q.y, q.z)), 0.0);
}
float sdTorus(vec3 p, vec2 t)
{
    vec2 q = vec2(length(p.xz) - t.x, p.y);
    return length(q) - t.y;
}
float sdCappedCylinder(vec3 p, float h, float r)
{
    vec2 d = abs(vec2(length(p.xz), p.y)) - vec2(r, h);
    return min(max(d.x, d.y), 0.0) + length(max(d, 0.0));
}
float sdCappedCone(vec3 p, float h, float r1, float r2)
{
    vec2 q = vec2(length(p.xz), p.y);
    vec2 k1 = vec2(r2, h);
    vec2 k2 = vec2(r2 - r1, 2.0 * h);
    vec2 ca = vec2(q.x - min(q.x, (q.y < 0.0) ? r1 : r2), abs(q.y) - h);
    vec2 cb = q - k1 + k2 * clamp(dot(k1 - q, k2) / dot2(k2), 0.0, 1.0);
    float s = (cb.x < 0.0 && ca.y < 0.0) ? -1.0 : 1.0;
    return s * sqrt(min(dot2(ca), dot2(cb)));
}
// Not IQ's sdEllipsoid: its value at the centre depends on the direction of approach, which breaks
// smooth CSG and meshing. This has the exact surface and changes by at most 1 per unit distance,
// but it underestimates distance. Keep in sync with Meshing/FrepField.cs.
float sdEllipsoid(vec3 p, vec3 r) // unit sphere scaled by r, times the smallest semi-axis
{
    return (length(p / r) - 1.0) * min(r.x, min(r.y, r.z));
}
// Unit square base centered at the origin, apex at (0, h, 0).
// IQ's version measures distance to the four slanted faces only; the base enters just through the sign.
// Below the base that overestimates (the ray steps through the floor and stops inside), and just above it
// the interior distance ignores the floor (normals there point at the side faces). Both patched at the end.
float sdPyramid(vec3 p, float h)
{
    float m2 = h * h + 0.25;
    p.xz = abs(p.xz);
    p.xz = (p.z > p.x) ? p.zx : p.xz;
    p.xz -= 0.5;
    vec3 q = vec3(p.z, h * p.y - 0.5 * p.x, h * p.x + 0.5 * p.y);
    float s = max(-q.x, 0.0);
    float t = clamp((q.y - 0.5 * p.z) / (m2 + 0.25), 0.0, 1.0);
    float a = m2 * (q.x + s) * (q.x + s) + q.y * q.y;
    float b = m2 * (q.x + 0.5 * t) * (q.x + 0.5 * t) + (q.y - m2 * t) * (q.y - m2 * t);
    float d2 = min(q.y, -q.x * m2 - q.y * 0.5) > 0.0 ? 0.0 : min(a, b);
    float d = sqrt((d2 + q.z * q.z) / m2) * sign(max(q.z, -p.y));
    // Below the base every point of the solid sits above the base square, so the base is nearest (exact).
    // p.xz here is already abs()'d and shifted by -0.5, so max(p.xz, 0) is the overhang past the square.
    if (p.y < 0.0) return length(vec3(max(p.x, 0.0), p.y, max(p.z, 0.0)));
    return max(d, -p.y); // inside: floor may be closer than the side faces; outside (d > 0): unchanged
}
float sdPyramidScaled(vec3 p, float h, float s) { return sdPyramid(p / s, h / s) * s; } // base side s
vec3 unpackColor(float packed)
{
    // round, not +0.5: above 2^23 floats step by 1, so 0xFFFFFF + 0.5 rounds up to 0x1000000 (white came out black).
    uint c = uint(round(packed));
    return vec3(float((c >> 16) & 255u), float((c >> 8) & 255u), float(c & 255u)) / 255.0;
}
// Same ops over vec4(rgb, d). Colors mix with IQ's smin weight, so they fade across the blend region
// (|a - b| < k) and are pure away from it; k = 0 picks the nearer operand's color.
vec4 cmin(vec4 a, vec4 b, float k)
{
    if (k <= 0.0) return a.w < b.w ? a : b;
    float h = clamp(0.5 + 0.5 * (b.w - a.w) / k, 0.0, 1.0);
    return vec4(mix(b.rgb, a.rgb, h), smin(a.w, b.w, k));
}
vec4 cmax(vec4 a, vec4 b, float k)
{
    if (k <= 0.0) return a.w > b.w ? a : b;
    float h = clamp(0.5 + 0.5 * (a.w - b.w) / k, 0.0, 1.0);
    return vec4(mix(b.rgb, a.rgb, h), smax(a.w, b.w, k));
}
vec4 csub(vec4 a, vec4 b, float k) { return vec4(a.rgb, smax(a.w, -b.w, k)); } // cut faces keep the base's color
// Affine map by three rows (xyz linear row, w translation): a node transform's inverse M⁻¹.
vec3 place(vec3 p, vec4 a, vec4 b, vec4 c) { return vec3(dot(a.xyz, p) + a.w, dot(b.xyz, p) + b.w, dot(c.xyz, p) + c.w); }
vec3 toLocal(vec3 p, vec4 o, vec4 x, vec4 y)
{
    vec3 d = p - o.xyz;
    return vec3(dot(d, x.xyz), dot(d, y.xyz), dot(d, cross(x.xyz, y.xyz)));
}
// x, y, z are the rows of A⁻¹. For a rigid frame they are the frame axes, so this matches toLocal.
vec3 toLocalAffine(vec3 p, vec4 o, vec4 x, vec4 y, vec4 z)
{
    vec3 d = p - o.xyz;
    return vec3(dot(d, x.xyz), dot(d, y.xyz), dot(d, z.xyz));
}

// IQ, https://iquilezles.org/articles/distfunctions/ (all in local space, Y-up)
float sdSphere(vec3 p, vec4 s) { return length(p - s.xyz) - s.w; }

// Domain warps: return the point to evaluate the child at; lip = local Lipschitz bound (child distance gets divided by it).
// Twist: a = (line start, rate rad/unit), d = (unit dir, extent = child radius around the axis, clamps the bound).
vec3 opTwist(vec3 p, vec4 a, vec4 d, out float lip)
{
    vec3 v = p - a.xyz;
    float h = dot(v, d.xyz);
    vec3 r = v - d.xyz * h;
    float ang = -a.w * h, c = cos(ang), s = sin(ang);
    float sh = abs(a.w) * min(length(r), d.w);
    lip = 0.5 * (sh + sqrt(sh * sh + 4.0)); // largest singular value of a shear by sh
    return a.xyz + d.xyz * h + r * c + cross(d.xyz, r) * s;
}
// Bend: a = (line start, length L), d = (unit dir, total angle >= 0), n = (unit bend direction, min radius for the bound).
// [0, L] along d bends into an arc toward n; straight (rigid) before the start and past the end.
vec3 opBend(vec3 p, vec4 a, vec4 d, vec4 n, out float lip)
{
    lip = 1.0;
    float beta = d.w, L = a.w;
    vec3 v = p - a.xyz;
    float h = dot(v, d.xyz);
    if (beta < 1e-5 || h <= 0.0) return p;
    float y = dot(v, n.xyz);
    vec3 b = v - d.xyz * h - n.xyz * y;
    float R = L / beta;
    vec2 c = vec2(h, R - y); // from the arc center
    float alpha = atan(c.x, c.y), h0, y0;
    if (alpha <= beta)
    {
        float rho = length(c);
        h0 = R * alpha;
        y0 = R - rho;
        lip = max(1.0, R / max(rho, n.w));
    }
    else
    {
        vec2 q = vec2(h, y) - R * vec2(sin(beta), 1.0 - cos(beta)); // from the arc end
        h0 = L + dot(q, vec2(cos(beta), sin(beta)));
        y0 = dot(q, vec2(-sin(beta), cos(beta)));
    }
    return a.xyz + d.xyz * h0 + n.xyz * y0 + b;
}
// Limited repetition (iquilezles.org/articles/sdfrepetition): o = (anchor = child center, spacing x), x = (unit box X,
// spacing y), y = (unit box Y, spacing z), lo/hi = copy index range per axis (box axes), r = child half-extent in cells.
// [c0, c1] = cells whose copy can be nearest to p: nearest cell + its neighbor on p's side (2x2x2), wider if copies
// overlap (r > 0.5). Past that range a copy is always farther than its neighbor one cell closer to p.
void repeatCells(vec3 p, vec4 o, vec4 x, vec4 y, vec4 lo, vec4 hi, vec4 r, out ivec3 c0, out ivec3 c1)
{
    vec3 l = toLocal(p, o, x, y) / max(vec3(o.w, x.w, y.w), vec3(1e-9));
    vec3 a = clamp(round(l), lo.xyz, hi.xyz);
    vec3 fwd = ceil(r.xyz), back = max(ceil(r.xyz - 0.5), 0.0);
    bvec3 up = greaterThanEqual(l, a);
    c0 = ivec3(max(a - mix(fwd, back, up), lo.xyz));
    c1 = ivec3(min(a + mix(back, fwd, up), hi.xyz));
}
vec3 repeatAt(vec3 p, vec4 o, vec4 x, vec4 y, ivec3 c)
{
    vec3 i = vec3(c) * vec3(o.w, x.w, y.w);
    return p - x.xyz * i.x - y.xyz * i.y - cross(x.xyz, y.xyz) * i.z;
}
// Neighbor copy for the blend above a Repeat. An offset that would fall outside the box is rejected
// instead of clamped: clamping lands on a copy already in the fold, and smin of a field with itself
// grows it by k/4 (the outer copies, several times over at a corner).
bool repeatCell(vec3 p, vec4 o, vec4 x, vec4 y, vec4 lo, vec4 hi, vec3 delta, out vec3 q)
{
    vec3 s = vec3(o.w, x.w, y.w);
    vec3 id = clamp(round(toLocal(p, o, x, y) / max(s, vec3(1e-9))), lo.xyz, hi.xyz) + delta;
    q = p - x.xyz * id.x * s.x - y.xyz * id.y * s.y - cross(x.xyz, y.xyz) * id.z * s.z;
    return all(greaterThanEqual(id, lo.xyz)) && all(lessThanEqual(id, hi.xyz));
}
    vec4 sceneTexel(int i) { return texelFetch(sceneData, ivec2(i & 1023, i >> 10), 0); }
    void profileSeg(vec2 p, int t, inout float pos, inout float neg)
    {
        vec4 a = sceneTexel(t), b = sceneTexel(t + 1);
        precise vec2 w = p - a.xy;
        precise float x = fma(w.x, a.z, w.y * a.w), y = fma(a.z, w.y, -(a.w * w.x));
        float k = b.x, hc = b.y, ye = b.z;
        precise float cosH = fma(-k, ye, 1.0);
        precise float ax = abs(x);
        precise float d2, sg;
        if (cosH * ax > hc * fma(-k, y, 1.0))
        {
            precise vec2 v = vec2(ax - hc, y - ye);
            d2 = fma(v.x, v.x, v.y * v.y);
            precise float fe = floor(b.w / 3.0);
            precise float f = x > 0.0 ? fe - 1.0 : b.w - 3.0 * fe - 1.0;
            sg = f != 0.0 ? f : (fma(cosH, v.y, -(k * hc * v.x)) > 0.0 ? -1.0 : 1.0);
        }
        else
        {
            precise float r2 = fma(x, x, y * y);
            precise float sd = fma(k, r2, -2.0 * y) / (1.0 + sqrt(max(0.0, fma(k * k, r2, fma(-2.0 * k, y, 1.0)))));
            d2 = sd * sd;
            sg = sd < 0.0 ? -1.0 : 1.0;
        }
        if (sg > 0.0) pos = min(pos, d2); else neg = min(neg, d2);
    }
    bool profileInside(vec2 p, int segBase, int count)
    {
        bool inside = false;
        for (int j = 0; j < count; j++)
        {
            vec4 a = sceneTexel(segBase + 2 * j), b = sceneTexel(segBase + 2 * j + 1);
            vec2 n = vec2(-a.w, a.z);
            vec2 pa = a.xy - a.zw * b.y + n * b.z, pb = a.xy + a.zw * b.y + n * b.z;
            if ((pa.y > p.y) != (pb.y > p.y) && p.x < pa.x + (p.y - pa.y) * (pb.x - pa.x) / (pb.y - pa.y)) inside = !inside;
            float k = b.x;
            if (k == 0.0) continue;
            vec2 w = p - a.xy;
            float x = dot(w, a.zw), y = a.z * w.y - a.w * w.x;
            float r2 = x * x + y * y;
            float sd = (k * r2 - 2.0 * y) / (1.0 + sqrt(max(0.0, 1.0 - 2.0 * k * y + k * k * r2)));
            if (k * sd < 0.0 && k * (b.z - y) > 0.0) inside = !inside;
        }
        return inside;
    }
    float sdProfile(vec2 p, vec4 g, vec4 n, vec4 l)
    {
        float pos = 1e30, neg = 1e30;
        int segBase = int(n.z);
        vec2 c = floor((p - g.xy) / g.z);
        if (c.x >= 0.0 && c.y >= 0.0 && c.x < n.x && c.y < n.y)
        {
            vec4 cell = sceneTexel(int(n.w) + int(c.y) * int(n.x) + int(c.x));
            int start = int(cell.x), count = int(cell.y), listBase = int(l.x);
            for (int j = 0; j < count; j++)
            {
                int e = start + j;
                vec4 q = sceneTexel(listBase + (e >> 2));
                int m = e & 3;
                float idx = m == 0 ? q.x : m == 1 ? q.y : m == 2 ? q.z : q.w;
                profileSeg(p, segBase + 2 * int(idx), pos, neg);
            }
        }
        else
        {
            int count = int(g.w), nodeCount = int(l.w), nodeBase = int(l.z);
            vec4 h = nodeCount > 0 ? sceneTexel(nodeBase) : vec4(0.0);
            if (nodeCount > 0 && abs(p.x - h.y) <= h.w && abs(p.y - h.z) <= h.w)
            {
                vec2 cc = clamp(c, vec2(0.0), n.xy - 1.0);
                profileSeg(p, segBase + 2 * int(sceneTexel(int(n.w) + int(cc.y) * int(n.x) + int(cc.x)).z), pos, neg);
                for (int i = 0; i < nodeCount; i++)
                {
                    vec4 a = sceneTexel(nodeBase + 1 + 2 * i);
                    precise vec2 e = max(max(a.xy - p, p - a.zw), 0.0);
                    precise float be = fma(e.x, e.x, e.y * e.y), bound = min(pos, neg) * h.x;
                    if (be > bound) continue;
                    vec4 b = sceneTexel(nodeBase + 2 + 2 * i);
                    int s0 = int(b.z), s1 = s0 + int(b.y);
                    for (int j = s0; j < s1; j++) profileSeg(p, segBase + 2 * j, pos, neg);
                }
            }
            else
                for (int j = 0; j < count; j++) profileSeg(p, segBase + 2 * j, pos, neg);
        }
        float best = min(pos, neg);
        float sg = pos < neg ? 1.0 : -1.0;
        if (abs(pos - neg) <= 2e-5 * best + l.y) sg = profileInside(p, segBase, int(g.w)) ? -1.0 : 1.0;
        return sg * sqrt(best);
    }
    float sdExtrude(vec3 q, float h, vec4 g, vec4 n, vec4 l)
    {
        float d = sdProfile(q.xy, g, n, l);
        vec2 w = vec2(d, abs(q.z) - h);
        return min(max(w.x, w.y), 0.0) + length(max(w, 0.0));
    }
// FFunctions (user code, see UserFn/), one per distinct program.


// s = distance to the selected roots (1e20 if none). map() drops it, so its code is dead there.
float mapSel(vec3 p, out float s)
{
    float p0 = (sdExtrude(toLocalAffine(p, u.data[0], u.data[1], u.data[2], u.data[3]), u.data[0].w, u.data[4], u.data[5], u.data[6])) * u.data[3].w;
    float p1 = sdSphere(p, u.data[7]);
    float n1 = p0;
    n1 = smin(n1, p1, u.data[9].x);
    s = 1e20;
    if (mod(floor(u.data[10].x * 1), 2.0) > 0.5) s = min(s, n1);
    float d = n1;
    return d;
}
float map(vec3 p) { float s; return mapSel(p, s); }
float selDist(vec3 p) { float s; mapSel(p, s); return s; }
// Only evaluated once per hit pixel, so the hot march loop stays float-only.
// zeb = 1 if p is within tol of a union node's surface (FZebra), else 0.
vec3 sceneColor(vec3 p, float tol, out float zeb)
{
    zeb = 0.0;
    vec4 p0 = vec4(unpackColor(u.data[8].x), (sdExtrude(toLocalAffine(p, u.data[0], u.data[1], u.data[2], u.data[3]), u.data[0].w, u.data[4], u.data[5], u.data[6])) * u.data[3].w);
    vec4 p1 = vec4(unpackColor(u.data[8].y), sdSphere(p, u.data[7]));
    vec4 n1 = p0;
    n1 = cmin(n1, p1, u.data[9].x);
    zeb = max(zeb, 1.0 - step(tol, abs(n1.w)));
    vec4 c = n1;
    return c.rgb;
}
// FZebra (Rhino-style): bands of the reflected view direction, measured in the camera frame so the stripes
// follow the view. Vertical stripes vary with the reflection's left/right component, horizontal with up/down.
vec3 zebra(vec3 rd, vec3 n)
{
    vec3 r = reflect(rd, n);
    float s = u.zebraCfg.y > 0.5 ? dot(r, u.camX.xyz) : dot(r, u.camY.xyz);
    float a = acos(clamp(s, -1.0, 1.0)) / 3.14159265 * u.zebraCfg.x;
    return step(0.5, fract(a)) > 0.5 ? unpackColor(u.zebraCfg.w) : unpackColor(u.zebraCfg.z);
}

void main()
{
    vec2 f = vNdc * 0.5 + 0.5;
    vec2 xy = mix(u.frustum.xz, u.frustum.yw, f);
    bool persp = u.camPos.w > 0.5;
    float near = u.camZ.w;
    vec3 ro, rd;
    if (persp)
    {
        ro = u.camPos.xyz;
        rd = normalize(u.camX.xyz * xy.x + u.camY.xyz * xy.y + u.camZ.xyz * near);
    }
    else
    {
        ro = u.camPos.xyz + u.camX.xyz * xy.x + u.camY.xyz * xy.y;
        rd = u.camZ.xyz;
    }
    // March only through the scene's bounding sphere, not Rhino's near/far: Rhino moves its clip planes
    // around while zooming, and starting a ray past the front of a surface lands inside the SDF (instant
    // hit, interior-gradient normals, i.e. the shape looks sliced).
    vec3 oc = ro - u.bound.xyz;
    float bb = dot(oc, rd);
    vec3 perp = oc - bb * rd; // closest approach; avoids |oc|^2 - r^2 cancellation when zoomed far out
    float disc = u.bound.w * u.bound.w - dot(perp, perp);
    if (u.bound.w <= 0.0 || disc < 0.0) discard;
    float h = sqrt(disc);
    float t = -bb - h, tMax = -bb + h;
    if (persp) t = max(t, 0.0); // nothing behind the eye
    if (tMax < t) discard;
    float eps = 0.0;
    bool hit = false;
    // Closest approach to a selected root in front of the hit: field value / pixel at the step where it was smallest.
    float nearSel = 1e20, tNear = 0.0, s = 1e20;
    for (int i = 0; i < 256; i++)
    {
        eps = u.params.z + u.params.y * t; // half-pixel footprint at t
        // Shrink the surface by params.x pixels so Rhino's wires stay visible around the shading.
        float d = mapSel(ro + rd * t, s) + u.params.x * 2.0 * eps;
        if (d < eps) { hit = true; break; }
        float ratio = s / (2.0 * eps);
        if (ratio < nearSel) { nearSel = ratio; tNear = t; }
        t += d;
        if (t > tMax) break;
    }
    // Selection band: just outside a selected root's silhouette, in front of whatever the ray hits (not on the root).
    // Fields that underestimate distance (ellipsoids, placements, node transforms) would widen it, so the width
    // is measured as value / |gradient| (first-order distance to the surface) at the closest approach.
    bool onSelected = hit && s < 2.0 * eps; // the hit surface is a selected root's (it is the field's min there)
    bool needSel = !onSelected && nearSel < 4.0 * u.selColor.w;
    if (!needSel && !hit) discard;
    float en = u.params.z + u.params.y * tNear;
    vec3 pn = ro + rd * tNear;
    vec3 p = ro + rd * t;
    vec3 g = vec3(0.0), n = vec3(0.0);
    [[dont_unroll]] for (int j = needSel ? 0 : 4; j < (hit ? 8 : 4); j++)
    {
        int m = j & 3;
        vec3 o = vec3(((m + 3) >> 1) & 1, (m >> 1) & 1, m & 1) * 2.0 - 1.0;
        bool sel = j < 4;
        float sv;
        float dv = mapSel(sel ? pn + o * en : p + o * eps, sv);
        if (sel) g += o * sv; else n += o * dv;
    }
    if (needSel)
    {
        g /= 4.0 * en;
        float dist = nearSel * 2.0 * en / max(length(g), 1e-6);
        if (dist / (2.0 * en) < u.selColor.w) { outColor = vec4(u.selColor.rgb, 1.0); GB(vec4(0.0, 0.0, 0.0, -2.0), vec4(0.0)); return; }
    }
    if (!hit) discard;
    n = normalize(n);
    // Object display color, lit as before: world +Z up = full color, -Z down = GREY x color.
    // The hit sits up to ~(1 + 2 x inset) eps inside the true surface; tol covers that with margin.
    float zeb;
    vec3 col = sceneColor(p, eps * (4.0 + 2.0 * u.params.x), zeb);
    // Zebra stripes are unlit (like Rhino's), so their edges read cleanly.
    if (u.zebraCfg.x > 0.0 && zeb > 0.5) { outColor = vec4(zebra(rd, n), 1.0); GB(vec4(p, -1.0), vec4(n, 0.0)); return; }
    outColor = vec4(col * mix(GREY, vec3(1.0), n.z * 0.5 + 0.5), 1.0);
    GB(vec4(p, 1.0), vec4(n, 0.0));
}