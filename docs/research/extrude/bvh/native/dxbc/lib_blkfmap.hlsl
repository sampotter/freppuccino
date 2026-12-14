Texture2D<float4> sceneData : register(t1);
SamplerState _sceneData_sampler : register(s1);

static float4 o;
static float3 vq;
static float4 vg;
static float4 vn;
static float4 vl;

struct SPIRV_Cross_Input
{
    float4 vg : TEXCOORD0;
    float4 vn : TEXCOORD1;
    float4 vl : TEXCOORD2;
    float3 vq : TEXCOORD3;
};

struct SPIRV_Cross_Output
{
    float4 o : SV_Target0;
};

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
    precise float2 _81 = p - a.xy;
    float2 w = _81;
    precise float _96 = w.y * a.w;
    float x = mad(w.x, a.z, _96);
    precise float _107 = a.w * w.x;
    float y = mad(a.z, w.y, -_107);
    float k = b.x;
    float hc = b.y;
    float ye = b.z;
    float cosH = mad(-k, ye, 1.0f);
    float ax = abs(x);
    float d2;
    float sg;
    if ((cosH * ax) > (hc * mad(-k, y, 1.0f)))
    {
        precise float _143 = ax - hc;
        precise float _146 = y - ye;
        float2 v = float2(_143, _146);
        precise float _157 = v.y * v.y;
        d2 = mad(v.x, v.x, _157);
        precise float _163 = b.w / 3.0f;
        float fe = floor(_163);
        float _169;
        if (x > 0.0f)
        {
            precise float _173 = fe - 1.0f;
            _169 = _173;
        }
        else
        {
            precise float _178 = 3.0f * fe;
            precise float _179 = b.w - _178;
            precise float _180 = _179 - 1.0f;
            _169 = _180;
        }
        float f = _169;
        float _185;
        if (f != 0.0f)
        {
            _185 = f;
        }
        else
        {
            precise float _195 = k * hc;
            precise float _198 = _195 * v.x;
            _185 = (mad(cosH, v.y, -_198) > 0.0f) ? (-1.0f) : 1.0f;
        }
        sg = _185;
    }
    else
    {
        precise float _211 = y * y;
        float r2 = mad(x, x, _211);
        precise float _218 = (-2.0f) * y;
        precise float _222 = k * k;
        precise float _225 = (-2.0f) * k;
        precise float _231 = 1.0f + sqrt(max(0.0f, mad(_222, r2, mad(_225, y, 1.0f))));
        precise float _232 = mad(k, r2, _218) / _231;
        float sd = _232;
        precise float _235 = sd * sd;
        d2 = _235;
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
        bool _323 = (pa.y > p.y) != (pb.y > p.y);
        bool _349;
        if (_323)
        {
            _349 = p.x < (pa.x + (((p.y - pa.y) * (pb.x - pa.x)) / (pb.y - pa.y)));
        }
        else
        {
            _349 = _323;
        }
        if (_349)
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
        bool _418 = (k * sd) < 0.0f;
        bool _428;
        if (_418)
        {
            _428 = (k * (b.z - y)) > 0.0f;
        }
        else
        {
            _428 = _418;
        }
        if (_428)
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
    bool _457 = c.x >= 0.0f;
    bool _463;
    if (_457)
    {
        _463 = c.y >= 0.0f;
    }
    else
    {
        _463 = _457;
    }
    bool _471;
    if (_463)
    {
        _471 = c.x < n.x;
    }
    else
    {
        _471 = _463;
    }
    bool _479;
    if (_471)
    {
        _479 = c.y < n.y;
    }
    else
    {
        _479 = _471;
    }
    if (_479)
    {
        int param = (int(n.w) + (int(c.y) * int(n.x))) + int(c.x);
        float4 cell = sceneTexel(param);
        int start = int(cell.x);
        int count = int(cell.y);
        int listBase = int(l.x);
        float _539;
        float _547;
        float _555;
        for (int j = 0; j < count; j++)
        {
            int e = start + j;
            int param_1 = listBase + (e >> 2);
            float4 q = sceneTexel(param_1);
            int m = e & 3;
            if (m == 0)
            {
                _539 = q.x;
            }
            else
            {
                if (m == 1)
                {
                    _547 = q.y;
                }
                else
                {
                    if (m == 2)
                    {
                        _555 = q.z;
                    }
                    else
                    {
                        _555 = q.w;
                    }
                    _547 = _555;
                }
                _539 = _547;
            }
            float idx = _539;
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
        float4 _599;
        if (nodeCount > 0)
        {
            int param_6 = nodeBase;
            _599 = sceneTexel(param_6);
        }
        else
        {
            _599 = 0.0f.xxxx;
        }
        float4 h = _599;
        bool _609 = nodeCount > 0;
        bool _621;
        if (_609)
        {
            _621 = abs(p.x - h.y) <= h.w;
        }
        else
        {
            _621 = _609;
        }
        bool _633;
        if (_621)
        {
            _633 = abs(p.y - h.z) <= h.w;
        }
        else
        {
            _633 = _621;
        }
        if (_633)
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
                precise float2 _697 = a.xy - p;
                precise float2 _701 = p - a.zw;
                float2 e_1 = max(max(_697, _701), 0.0f.xx);
                precise float _714 = e_1.y * e_1.y;
                float be = mad(e_1.x, e_1.x, _714);
                precise float _722 = min(pos, neg) * h.x;
                float bound = _722;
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

void frag_main()
{
    float3 param = vq;
    float param_1 = 1.0f;
    float4 param_2 = vg;
    float4 param_3 = vn;
    float4 param_4 = vl;
    o = sdExtrude(param, param_1, param_2, param_3, param_4).xxxx;
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    vq = stage_input.vq;
    vg = stage_input.vg;
    vn = stage_input.vn;
    vl = stage_input.vl;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.o = o;
    return stage_output;
}
