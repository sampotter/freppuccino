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
    precise float _90 = w.x * a.z;
    precise float _97 = w.y * a.w;
    precise float _98 = _90 + _97;
    float x = _98;
    precise float _104 = a.z * w.y;
    precise float _109 = a.w * w.x;
    precise float _110 = _104 - _109;
    float y = _110;
    float k = b.x;
    float hc = b.y;
    float ye = b.z;
    precise float _124 = k * ye;
    precise float _125 = 1.0f - _124;
    float cosH = _125;
    float ax = abs(x);
    precise float _132 = cosH * ax;
    float lhs = _132;
    precise float _137 = k * y;
    precise float _138 = 1.0f - _137;
    precise float _139 = hc * _138;
    float rhs = _139;
    float d2;
    float sg;
    if (lhs > rhs)
    {
        precise float _148 = ax - hc;
        precise float _151 = y - ye;
        float2 v = float2(_148, _151);
        precise float _158 = v.x * v.x;
        precise float _163 = v.y * v.y;
        precise float _164 = _158 + _163;
        d2 = _164;
        float fe = floor(b.w / 3.0f);
        float _175;
        if (x > 0.0f)
        {
            _175 = fe - 1.0f;
        }
        else
        {
            _175 = (b.w - (3.0f * fe)) - 1.0f;
        }
        float f = _175;
        float _191;
        if (f != 0.0f)
        {
            _191 = f;
        }
        else
        {
            _191 = (((cosH * v.y) - ((k * hc) * v.x)) > 0.0f) ? (-1.0f) : 1.0f;
        }
        sg = _191;
    }
    else
    {
        precise float _215 = x * x;
        precise float _218 = y * y;
        precise float _219 = _215 + _218;
        float r2 = _219;
        precise float _223 = k * r2;
        precise float _226 = 2.0f * y;
        precise float _227 = _223 - _226;
        precise float _229 = 2.0f * k;
        precise float _231 = _229 * y;
        precise float _232 = 1.0f - _231;
        precise float _235 = k * k;
        precise float _237 = _235 * r2;
        precise float _238 = _232 + _237;
        precise float _241 = 1.0f + sqrt(max(0.0f, _238));
        precise float _242 = _227 / _241;
        float sd = _242;
        precise float _245 = sd * sd;
        d2 = _245;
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
        bool _333 = (pa.y > p.y) != (pb.y > p.y);
        bool _359;
        if (_333)
        {
            _359 = p.x < (pa.x + (((p.y - pa.y) * (pb.x - pa.x)) / (pb.y - pa.y)));
        }
        else
        {
            _359 = _333;
        }
        if (_359)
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
        bool _427 = (k * sd) < 0.0f;
        bool _437;
        if (_427)
        {
            _437 = (k * (b.z - y)) > 0.0f;
        }
        else
        {
            _437 = _427;
        }
        if (_437)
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
    bool _466 = c.x >= 0.0f;
    bool _472;
    if (_466)
    {
        _472 = c.y >= 0.0f;
    }
    else
    {
        _472 = _466;
    }
    bool _480;
    if (_472)
    {
        _480 = c.x < n.x;
    }
    else
    {
        _480 = _472;
    }
    bool _488;
    if (_480)
    {
        _488 = c.y < n.y;
    }
    else
    {
        _488 = _480;
    }
    if (_488)
    {
        int param = (int(n.w) + (int(c.y) * int(n.x))) + int(c.x);
        float4 cell = sceneTexel(param);
        int start = int(cell.x);
        int count = int(cell.y);
        int listBase = int(l.x);
        float _548;
        float _556;
        float _564;
        for (int j = 0; j < count; j++)
        {
            int e = start + j;
            int param_1 = listBase + (e >> 2);
            float4 q = sceneTexel(param_1);
            int m = e & 3;
            if (m == 0)
            {
                _548 = q.x;
            }
            else
            {
                if (m == 1)
                {
                    _556 = q.y;
                }
                else
                {
                    if (m == 2)
                    {
                        _564 = q.z;
                    }
                    else
                    {
                        _564 = q.w;
                    }
                    _556 = _564;
                }
                _548 = _556;
            }
            float idx = _548;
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
        float4 _608;
        if (nodeCount > 0)
        {
            int param_6 = nodeBase;
            _608 = sceneTexel(param_6);
        }
        else
        {
            _608 = 0.0f.xxxx;
        }
        float4 h = _608;
        bool _618 = nodeCount > 0;
        bool _630;
        if (_618)
        {
            _630 = abs(p.x - h.y) <= h.w;
        }
        else
        {
            _630 = _618;
        }
        bool _642;
        if (_630)
        {
            _642 = abs(p.y - h.z) <= h.w;
        }
        else
        {
            _642 = _630;
        }
        if (_642)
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
            int i = 0;
            while (i < nodeCount)
            {
                int param_12 = (nodeBase + 1) + (2 * i);
                float4 a = sceneTexel(param_12);
                int param_13 = (nodeBase + 2) + (2 * i);
                float4 b = sceneTexel(param_13);
                precise float2 _714 = a.xy - p;
                precise float2 _718 = p - a.zw;
                float2 e_1 = max(max(_714, _718), 0.0f.xx);
                precise float _727 = e_1.x * e_1.x;
                precise float _732 = e_1.y * e_1.y;
                precise float _733 = _727 + _732;
                float be = _733;
                precise float _740 = min(pos, neg) * h.x;
                float bound = _740;
                if (be > bound)
                {
                    i = int(b.x);
                    continue;
                }
                if (b.y > 0.0f)
                {
                    float2 param_14 = p;
                    int param_15 = segBase + (2 * int(b.z));
                    float param_16 = pos;
                    float param_17 = neg;
                    profileSeg(param_14, param_15, param_16, param_17);
                    pos = param_16;
                    neg = param_17;
                    if (b.y > 1.0f)
                    {
                        float2 param_18 = p;
                        int param_19 = segBase + (2 * int(b.w));
                        float param_20 = pos;
                        float param_21 = neg;
                        profileSeg(param_18, param_19, param_20, param_21);
                        pos = param_20;
                        neg = param_21;
                    }
                    i = int(b.x);
                }
                else
                {
                    i++;
                }
            }
        }
        else
        {
            for (int j_1 = 0; j_1 < count_1; j_1++)
            {
                float2 param_22 = p;
                int param_23 = segBase + (2 * j_1);
                float param_24 = pos;
                float param_25 = neg;
                profileSeg(param_22, param_23, param_24, param_25);
                pos = param_24;
                neg = param_25;
            }
        }
    }
    float best = min(pos, neg);
    float sg = (pos < neg) ? 1.0f : (-1.0f);
    if (abs(pos - neg) <= ((1.9999999494757503271102905273438e-05f * best) + l.y))
    {
        float2 param_26 = p;
        int param_27 = segBase;
        int param_28 = int(g.w);
        sg = profileInside(param_26, param_27, param_28) ? (-1.0f) : 1.0f;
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
