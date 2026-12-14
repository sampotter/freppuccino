cbuffer Frame : register(b0)
{
    float4 u_camPos : packoffset(c0);
    float4 u_camX : packoffset(c1);
    float4 u_camY : packoffset(c2);
    float4 u_camZ : packoffset(c3);
    float4 u_frustum : packoffset(c4);
    float4 u_params : packoffset(c5);
    float4 u_bound : packoffset(c6);
    float4 u_zebraCfg : packoffset(c7);
    float4 u_selColor : packoffset(c8);
    float4 u_data[11] : packoffset(c9);
};

Texture2D<float4> sceneData : register(t1);
SamplerState _sceneData_sampler : register(s1);

static float2 vNdc;
static float4 outColor;
static float4 outPos;
static float4 outNrm;

struct SPIRV_Cross_Input
{
    float2 vNdc : TEXCOORD0;
};

struct SPIRV_Cross_Output
{
    float4 outColor : SV_Target0;
    float4 outPos : SV_Target1;
    float4 outNrm : SV_Target2;
};

float mod(float x, float y)
{
    return x - y * floor(x / y);
}

float2 mod(float2 x, float2 y)
{
    return x - y * floor(x / y);
}

float3 mod(float3 x, float3 y)
{
    return x - y * floor(x / y);
}

float4 mod(float4 x, float4 y)
{
    return x - y * floor(x / y);
}

float3 toLocalAffine(float3 p, float4 o, float4 x, float4 y, float4 z)
{
    float3 d = p - o.xyz;
    return float3(dot(d, x.xyz), dot(d, y.xyz), dot(d, z.xyz));
}

float4 sceneTexel(int i)
{
    return sceneData.Load(int3(int2(i & 1023, i >> 10), 0));
}

void profileSeg(float2 p, int t, inout float pos, inout float neg)
{
    int param = t;
    float4 a = sceneTexel(param);
    int param_1 = t + 1;
    float4 b = sceneTexel(param_1);
    precise float2 _265 = p - a.xy;
    float2 w = _265;
    precise float _278 = w.y * a.w;
    float x = mad(w.x, a.z, _278);
    precise float _289 = a.w * w.x;
    float y = mad(a.z, w.y, -_289);
    float k = b.x;
    float hc = b.y;
    float ye = b.z;
    float cosH = mad(-k, ye, 1.0f);
    float ax = abs(x);
    float d2;
    float sg;
    if ((cosH * ax) > (hc * mad(-k, y, 1.0f)))
    {
        precise float _324 = ax - hc;
        precise float _327 = y - ye;
        float2 v = float2(_324, _327);
        precise float _338 = v.y * v.y;
        d2 = mad(v.x, v.x, _338);
        precise float _344 = b.w / 3.0f;
        float fe = floor(_344);
        float _349;
        if (x > 0.0f)
        {
            precise float _353 = fe - 1.0f;
            _349 = _353;
        }
        else
        {
            precise float _358 = 3.0f * fe;
            precise float _359 = b.w - _358;
            precise float _360 = _359 - 1.0f;
            _349 = _360;
        }
        float f = _349;
        float _365;
        if (f != 0.0f)
        {
            _365 = f;
        }
        else
        {
            precise float _375 = k * hc;
            precise float _378 = _375 * v.x;
            _365 = (mad(cosH, v.y, -_378) > 0.0f) ? (-1.0f) : 1.0f;
        }
        sg = _365;
    }
    else
    {
        precise float _391 = y * y;
        float r2 = mad(x, x, _391);
        precise float _398 = (-2.0f) * y;
        precise float _402 = k * k;
        precise float _405 = (-2.0f) * k;
        precise float _411 = 1.0f + sqrt(max(0.0f, mad(_402, r2, mad(_405, y, 1.0f))));
        precise float _412 = mad(k, r2, _398) / _411;
        float sd = _412;
        precise float _415 = sd * sd;
        d2 = _415;
        sg = (sd < 0.0f) ? (-1.0f) : 1.0f;
    }
    if (sg > 0.0f)
    {
        pos = min(pos, d2);
    }
    else
    {
        neg = min(neg, d2);
    }
}

bool profileInside(float2 p, int segBase, int count)
{
    bool inside = false;
    for (int j = 0; j < count; j++)
    {
        int param = segBase + (2 * j);
        float4 a = sceneTexel(param);
        int param_1 = (segBase + (2 * j)) + 1;
        float4 b = sceneTexel(param_1);
        float2 n = float2(-a.w, a.z);
        float2 pa = (a.xy - (a.zw * b.y)) + (n * b.z);
        float2 pb = (a.xy + (a.zw * b.y)) + (n * b.z);
        bool _503 = (pa.y > p.y) != (pb.y > p.y);
        bool _529;
        if (_503)
        {
            _529 = p.x < (pa.x + (((p.y - pa.y) * (pb.x - pa.x)) / (pb.y - pa.y)));
        }
        else
        {
            _529 = _503;
        }
        if (_529)
        {
            inside = !inside;
        }
        float k = b.x;
        if (k == 0.0f)
        {
            continue;
        }
        float2 w = p - a.xy;
        float x = dot(w, a.zw);
        float y = (a.z * w.y) - (a.w * w.x);
        float r2 = (x * x) + (y * y);
        float sd = ((k * r2) - (2.0f * y)) / (1.0f + sqrt(max(0.0f, (1.0f - ((2.0f * k) * y)) + ((k * k) * r2))));
        bool _598 = (k * sd) < 0.0f;
        bool _608;
        if (_598)
        {
            _608 = (k * (b.z - y)) > 0.0f;
        }
        else
        {
            _608 = _598;
        }
        if (_608)
        {
            inside = !inside;
        }
    }
    return inside;
}

float sdProfile(float2 p, float4 g, float4 n, float4 l)
{
    float pos = 1000000015047466219876688855040.0f;
    float neg = 1000000015047466219876688855040.0f;
    int segBase = int(n.z);
    float2 c = floor((p - g.xy) / g.z.xx);
    bool _637 = c.x >= 0.0f;
    bool _643;
    if (_637)
    {
        _643 = c.y >= 0.0f;
    }
    else
    {
        _643 = _637;
    }
    bool _651;
    if (_643)
    {
        _651 = c.x < n.x;
    }
    else
    {
        _651 = _643;
    }
    bool _659;
    if (_651)
    {
        _659 = c.y < n.y;
    }
    else
    {
        _659 = _651;
    }
    if (_659)
    {
        int param = (int(n.w) + (int(c.y) * int(n.x))) + int(c.x);
        float4 cell = sceneTexel(param);
        int start = int(cell.x);
        int count = int(cell.y);
        int listBase = int(l.x);
        float _719;
        float _727;
        float _735;
        for (int j = 0; j < count; j++)
        {
            int e = start + j;
            int param_1 = listBase + (e >> 2);
            float4 q = sceneTexel(param_1);
            int m = e & 3;
            if (m == 0)
            {
                _719 = q.x;
            }
            else
            {
                if (m == 1)
                {
                    _727 = q.y;
                }
                else
                {
                    if (m == 2)
                    {
                        _735 = q.z;
                    }
                    else
                    {
                        _735 = q.w;
                    }
                    _727 = _735;
                }
                _719 = _727;
            }
            float idx = _719;
            float2 param_2 = p;
            int param_3 = segBase + (2 * int(idx));
            float param_4 = pos;
            float param_5 = neg;
            profileSeg(param_2, param_3, param_4, param_5);
            pos = param_4;
            neg = param_5;
        }
    }
    else
    {
        int count_1 = int(g.w);
        int nodeCount = int(l.w);
        int nodeBase = int(l.z);
        float4 _779;
        if (nodeCount > 0)
        {
            int param_6 = nodeBase;
            _779 = sceneTexel(param_6);
        }
        else
        {
            _779 = 0.0f.xxxx;
        }
        float4 h = _779;
        bool _789 = nodeCount > 0;
        bool _801;
        if (_789)
        {
            _801 = abs(p.x - h.y) <= h.w;
        }
        else
        {
            _801 = _789;
        }
        bool _813;
        if (_801)
        {
            _813 = abs(p.y - h.z) <= h.w;
        }
        else
        {
            _813 = _801;
        }
        if (_813)
        {
            float2 cc = clamp(c, 0.0f.xx, n.xy - 1.0f.xx);
            int param_7 = (int(n.w) + (int(cc.y) * int(n.x))) + int(cc.x);
            float2 param_8 = p;
            int param_9 = segBase + (2 * int(sceneTexel(param_7).z));
            float param_10 = pos;
            float param_11 = neg;
            profileSeg(param_8, param_9, param_10, param_11);
            pos = param_10;
            neg = param_11;
            for (int i = 0; i < nodeCount; i++)
            {
                int param_12 = (nodeBase + 1) + (2 * i);
                float4 a = sceneTexel(param_12);
                precise float2 _877 = a.xy - p;
                precise float2 _881 = p - a.zw;
                float2 e_1 = max(max(_877, _881), 0.0f.xx);
                precise float _894 = e_1.y * e_1.y;
                float be = mad(e_1.x, e_1.x, _894);
                precise float _902 = min(pos, neg) * h.x;
                float bound = _902;
                if (be > bound)
                {
                    continue;
                }
                int param_13 = (nodeBase + 2) + (2 * i);
                float4 b = sceneTexel(param_13);
                int s0 = int(b.z);
                int s1 = s0 + int(b.y);
                for (int j_1 = s0; j_1 < s1; j_1++)
                {
                    float2 param_14 = p;
                    int param_15 = segBase + (2 * j_1);
                    float param_16 = pos;
                    float param_17 = neg;
                    profileSeg(param_14, param_15, param_16, param_17);
                    pos = param_16;
                    neg = param_17;
                }
            }
        }
        else
        {
            for (int j_2 = 0; j_2 < count_1; j_2++)
            {
                float2 param_18 = p;
                int param_19 = segBase + (2 * j_2);
                float param_20 = pos;
                float param_21 = neg;
                profileSeg(param_18, param_19, param_20, param_21);
                pos = param_20;
                neg = param_21;
            }
        }
    }
    float best = min(pos, neg);
    float sg = (pos < neg) ? 1.0f : (-1.0f);
    if (abs(pos - neg) <= ((1.9999999494757503271102905273438e-05f * best) + l.y))
    {
        float2 param_22 = p;
        int param_23 = segBase;
        int param_24 = int(g.w);
        sg = profileInside(param_22, param_23, param_24) ? (-1.0f) : 1.0f;
    }
    return sg * sqrt(best);
}

float sdExtrude(float3 q, float h, float4 g, float4 n, float4 l)
{
    float2 param = q.xy;
    float4 param_1 = g;
    float4 param_2 = n;
    float4 param_3 = l;
    float d = sdProfile(param, param_1, param_2, param_3);
    float2 w = float2(d, abs(q.z) - h);
    return min(max(w.x, w.y), 0.0f) + length(max(w, 0.0f.xx));
}

float sdSphere(float3 p, float4 s)
{
    return length(p - s.xyz) - s.w;
}

float smin(float a, float b, float k)
{
    if (k <= 0.0f)
    {
        return min(a, b);
    }
    float h = max(k - abs(a - b), 0.0f) / k;
    return min(a, b) - (((h * h) * k) * 0.25f);
}

float mapSel(float3 p, inout float s)
{
    float3 param = p;
    float4 param_1 = u_data[0];
    float4 param_2 = u_data[1];
    float4 param_3 = u_data[2];
    float4 param_4 = u_data[3];
    float3 param_5 = toLocalAffine(param, param_1, param_2, param_3, param_4);
    float param_6 = u_data[0].w;
    float4 param_7 = u_data[4];
    float4 param_8 = u_data[5];
    float4 param_9 = u_data[6];
    float p0 = sdExtrude(param_5, param_6, param_7, param_8, param_9) * u_data[3].w;
    float3 param_10 = p;
    float4 param_11 = u_data[7];
    float p1 = sdSphere(param_10, param_11);
    float n1 = p0;
    float param_12 = n1;
    float param_13 = p1;
    float param_14 = u_data[9].x;
    n1 = smin(param_12, param_13, param_14);
    s = 100000002004087734272.0f;
    if (mod(floor(u_data[10].x * 1.0f), 2.0f) > 0.5f)
    {
        s = min(s, n1);
    }
    float d = n1;
    return d;
}

float3 unpackColor(float _packed)
{
    uint c = uint(round(_packed));
    return float3(float((c >> uint(16)) & 255u), float((c >> uint(8)) & 255u), float(c & 255u)) / 255.0f.xxx;
}

float4 cmin(float4 a, float4 b, float k)
{
    if (k <= 0.0f)
    {
        bool4 _165 = (a.w < b.w).xxxx;
        return float4(_165.x ? a.x : b.x, _165.y ? a.y : b.y, _165.z ? a.z : b.z, _165.w ? a.w : b.w);
    }
    float h = clamp(0.5f + ((0.5f * (b.w - a.w)) / k), 0.0f, 1.0f);
    float param = a.w;
    float param_1 = b.w;
    float param_2 = k;
    return float4(lerp(b.xyz, a.xyz, h.xxx), smin(param, param_1, param_2));
}

float3 sceneColor(float3 p, float tol, inout float zeb)
{
    zeb = 0.0f;
    float param = u_data[8].x;
    float3 param_1 = p;
    float4 param_2 = u_data[0];
    float4 param_3 = u_data[1];
    float4 param_4 = u_data[2];
    float4 param_5 = u_data[3];
    float3 param_6 = toLocalAffine(param_1, param_2, param_3, param_4, param_5);
    float param_7 = u_data[0].w;
    float4 param_8 = u_data[4];
    float4 param_9 = u_data[5];
    float4 param_10 = u_data[6];
    float4 p0 = float4(unpackColor(param), sdExtrude(param_6, param_7, param_8, param_9, param_10) * u_data[3].w);
    float param_11 = u_data[8].y;
    float3 param_12 = p;
    float4 param_13 = u_data[7];
    float4 p1 = float4(unpackColor(param_11), sdSphere(param_12, param_13));
    float4 n1 = p0;
    float4 param_14 = n1;
    float4 param_15 = p1;
    float param_16 = u_data[9].x;
    n1 = cmin(param_14, param_15, param_16);
    zeb = max(zeb, 1.0f - step(tol, abs(n1.w)));
    float4 c = n1;
    return c.xyz;
}

float3 zebra(float3 rd, float3 n)
{
    float3 r = reflect(rd, n);
    float _1218;
    if (u_zebraCfg.y > 0.5f)
    {
        _1218 = dot(r, u_camX.xyz);
    }
    else
    {
        _1218 = dot(r, u_camY.xyz);
    }
    float s = _1218;
    float a = (acos(clamp(s, -1.0f, 1.0f)) / 3.1415927410125732421875f) * u_zebraCfg.x;
    float3 _1246;
    if (step(0.5f, frac(a)) > 0.5f)
    {
        float param = u_zebraCfg.w;
        _1246 = unpackColor(param);
    }
    else
    {
        float param_1 = u_zebraCfg.z;
        _1246 = unpackColor(param_1);
    }
    return _1246;
}

void frag_main()
{
    float2 f = (vNdc * 0.5f) + 0.5f.xx;
    float2 xy = lerp(u_frustum.xz, u_frustum.yw, f);
    bool persp = u_camPos.w > 0.5f;
    float near = u_camZ.w;
    float3 ro;
    float3 rd;
    if (persp)
    {
        ro = u_camPos.xyz;
        rd = normalize(((u_camX.xyz * xy.x) + (u_camY.xyz * xy.y)) + (u_camZ.xyz * near));
    }
    else
    {
        ro = (u_camPos.xyz + (u_camX.xyz * xy.x)) + (u_camY.xyz * xy.y);
        rd = u_camZ.xyz;
    }
    float3 oc = ro - u_bound.xyz;
    float bb = dot(oc, rd);
    float3 perp = oc - (rd * bb);
    float disc = (u_bound.w * u_bound.w) - dot(perp, perp);
    if ((u_bound.w <= 0.0f) || (disc < 0.0f))
    {
        discard;
    }
    float h = sqrt(disc);
    float t = (-bb) - h;
    float tMax = (-bb) + h;
    if (persp)
    {
        t = max(t, 0.0f);
    }
    if (tMax < t)
    {
        discard;
    }
    float eps = 0.0f;
    bool hit = false;
    float nearSel = 100000002004087734272.0f;
    float tNear = 0.0f;
    float s = 100000002004087734272.0f;
    float param_1;
    for (int i = 0; i < 256; i++)
    {
        eps = u_params.z + (u_params.y * t);
        float3 param = ro + (rd * t);
        float _1421 = mapSel(param, param_1);
        s = param_1;
        float d = _1421 + ((u_params.x * 2.0f) * eps);
        if (d < eps)
        {
            hit = true;
            break;
        }
        float ratio = s / (2.0f * eps);
        if (ratio < nearSel)
        {
            nearSel = ratio;
            tNear = t;
        }
        t += d;
        if (t > tMax)
        {
            break;
        }
    }
    bool _1467;
    if (hit)
    {
        _1467 = s < (2.0f * eps);
    }
    else
    {
        _1467 = hit;
    }
    bool onSelected = _1467;
    bool _1470 = !onSelected;
    bool _1479;
    if (_1470)
    {
        _1479 = nearSel < (4.0f * u_selColor.w);
    }
    else
    {
        _1479 = _1470;
    }
    bool needSel = _1479;
    if ((!needSel) && (!hit))
    {
        discard;
    }
    float en = u_params.z + (u_params.y * tNear);
    float3 pn = ro + (rd * tNear);
    float3 p = ro + (rd * t);
    float3 g = 0.0f.xxx;
    float3 n = 0.0f.xxx;
    int _1513 = needSel ? 0 : 4;
    float3 _1548;
    float param_3;
    [loop]
    for (int j = _1513; j < (hit ? 8 : 4); j++)
    {
        int m = j & 3;
        float3 o = (float3(float(((m + 3) >> 1) & 1), float((m >> 1) & 1), float(m & 1)) * 2.0f) - 1.0f.xxx;
        bool sel = j < 4;
        if (sel)
        {
            _1548 = pn + (o * en);
        }
        else
        {
            _1548 = p + (o * eps);
        }
        float3 param_2 = _1548;
        float _1566 = mapSel(param_2, param_3);
        float sv = param_3;
        float dv = _1566;
        if (sel)
        {
            g += (o * sv);
        }
        else
        {
            n += (o * dv);
        }
    }
    if (needSel)
    {
        g /= (4.0f * en).xxx;
        float dist = ((nearSel * 2.0f) * en) / max(length(g), 9.9999999747524270787835121154785e-07f);
        if ((dist / (2.0f * en)) < u_selColor.w)
        {
            outColor = float4(u_selColor.xyz, 1.0f);
            outPos = float4(0.0f, 0.0f, 0.0f, -2.0f);
            outNrm = 0.0f.xxxx;
            return;
        }
    }
    if (!hit)
    {
        discard;
    }
    n = normalize(n);
    float3 param_4 = p;
    float param_5 = eps * (4.0f + (2.0f * u_params.x));
    float param_6;
    float3 _1643 = sceneColor(param_4, param_5, param_6);
    float zeb = param_6;
    float3 col = _1643;
    if ((u_zebraCfg.x > 0.0f) && (zeb > 0.5f))
    {
        float3 param_7 = rd;
        float3 param_8 = n;
        outColor = float4(zebra(param_7, param_8), 1.0f);
        outPos = float4(p, -1.0f);
        outNrm = float4(n, 0.0f);
        return;
    }
    outColor = float4(col * lerp(0.7799999713897705078125f.xxx, 1.0f.xxx, ((n.z * 0.5f) + 0.5f).xxx), 1.0f);
    outPos = float4(p, 1.0f);
    outNrm = float4(n, 0.0f);
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    vNdc = stage_input.vNdc;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.outColor = outColor;
    stage_output.outPos = outPos;
    stage_output.outNrm = outNrm;
    return stage_output;
}
