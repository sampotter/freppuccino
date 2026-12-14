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
    float2 w = p - a.xy;
    float x = dot(w, a.zw);
    float y = (a.z * w.y) - (a.w * w.x);
    float k = b.x;
    float hc = b.y;
    float ye = b.z;
    float cosH = 1.0f - (k * ye);
    float ax = abs(x);
    float d2;
    float sg;
    if ((cosH * ax) > (hc * (1.0f - (k * y))))
    {
        float2 v = float2(ax - hc, y - ye);
        d2 = dot(v, v);
        float fe = floor(b.w / 3.0f);
        float _156;
        if (x > 0.0f)
        {
            _156 = fe - 1.0f;
        }
        else
        {
            _156 = (b.w - (3.0f * fe)) - 1.0f;
        }
        float f = _156;
        float _172;
        if (f != 0.0f)
        {
            _172 = f;
        }
        else
        {
            _172 = (((cosH * v.y) - ((k * hc) * v.x)) > 0.0f) ? (-1.0f) : 1.0f;
        }
        sg = _172;
    }
    else
    {
        float r2 = (x * x) + (y * y);
        float sd = ((k * r2) - (2.0f * y)) / (1.0f + sqrt(max(0.0f, (1.0f - ((2.0f * k) * y)) + ((k * k) * r2))));
        d2 = sd * sd;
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
        bool _314 = (pa.y > p.y) != (pb.y > p.y);
        bool _340;
        if (_314)
        {
            _340 = p.x < (pa.x + (((p.y - pa.y) * (pb.x - pa.x)) / (pb.y - pa.y)));
        }
        else
        {
            _340 = _314;
        }
        if (_340)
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
        bool _408 = (k * sd) < 0.0f;
        bool _418;
        if (_408)
        {
            _418 = (k * (b.z - y)) > 0.0f;
        }
        else
        {
            _418 = _408;
        }
        if (_418)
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
    bool _447 = c.x >= 0.0f;
    bool _453;
    if (_447)
    {
        _453 = c.y >= 0.0f;
    }
    else
    {
        _453 = _447;
    }
    bool _461;
    if (_453)
    {
        _461 = c.x < n.x;
    }
    else
    {
        _461 = _453;
    }
    bool _469;
    if (_461)
    {
        _469 = c.y < n.y;
    }
    else
    {
        _469 = _461;
    }
    if (_469)
    {
        int param = (int(n.w) + (int(c.y) * int(n.x))) + int(c.x);
        float4 cell = sceneTexel(param);
        int start = int(cell.x);
        int count = int(cell.y);
        int listBase = int(l.x);
        float _529;
        float _537;
        float _545;
        for (int j = 0; j < count; j++)
        {
            int e = start + j;
            int param_1 = listBase + (e >> 2);
            float4 q = sceneTexel(param_1);
            int m = e & 3;
            if (m == 0)
            {
                _529 = q.x;
            }
            else
            {
                if (m == 1)
                {
                    _537 = q.y;
                }
                else
                {
                    if (m == 2)
                    {
                        _545 = q.z;
                    }
                    else
                    {
                        _545 = q.w;
                    }
                    _537 = _545;
                }
                _529 = _537;
            }
            float idx = _529;
            float2 param_2 = p;
            int param_3 = segBase + (2 * int(idx));
            float param_4 = pos;
            float param_5 = neg;
            profileSeg(param_2, param_3, param_4, param_5);
            pos = param_4;
            neg = param_5;
        }
        int _575 = count - 1;
        float _600;
        float _608;
        float _616;
        for (int j_1 = _575; j_1 >= 0; j_1--)
        {
            int e_1 = start + j_1;
            int param_6 = listBase + (e_1 >> 2);
            float4 q_1 = sceneTexel(param_6);
            int m_1 = e_1 & 3;
            if (m_1 == 0)
            {
                _600 = q_1.x;
            }
            else
            {
                if (m_1 == 1)
                {
                    _608 = q_1.y;
                }
                else
                {
                    if (m_1 == 2)
                    {
                        _616 = q_1.z;
                    }
                    else
                    {
                        _616 = q_1.w;
                    }
                    _608 = _616;
                }
                _600 = _608;
            }
            float idx_1 = _600;
            float2 param_7 = p;
            int param_8 = segBase + (2 * int(idx_1));
            float param_9 = pos;
            float param_10 = neg;
            profileSeg(param_7, param_8, param_9, param_10);
            pos = param_9;
            neg = param_10;
        }
    }
    else
    {
        int count_1 = int(g.w);
        for (int j_2 = 0; j_2 < count_1; j_2++)
        {
            float2 param_11 = p;
            int param_12 = segBase + (2 * j_2);
            float param_13 = pos;
            float param_14 = neg;
            profileSeg(param_11, param_12, param_13, param_14);
            pos = param_13;
            neg = param_14;
        }
    }
    float best = min(pos, neg);
    float sg = (pos < neg) ? 1.0f : (-1.0f);
    if (abs(pos - neg) <= ((1.9999999494757503271102905273438e-05f * best) + l.y))
    {
        float2 param_15 = p;
        int param_16 = segBase;
        int param_17 = int(g.w);
        sg = profileInside(param_15, param_16, param_17) ? (-1.0f) : 1.0f;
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
