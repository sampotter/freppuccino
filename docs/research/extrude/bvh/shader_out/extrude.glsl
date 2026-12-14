#version 410

uniform sampler2D sceneData;

layout(location = 0) out vec4 o;
layout(location = 3) in vec3 vq;
layout(location = 0) in vec4 vg;
layout(location = 1) in vec4 vn;
layout(location = 2) in vec4 vl;

vec4 sceneTexel(int i)
{
    return texelFetch(sceneData, ivec2(i & 1023, i >> 10), 0);
}

void profileSeg(vec2 p, int t, inout float pos, inout float neg)
{
    int param = t;
    vec4 a = sceneTexel(param);
    int param_1 = t + 1;
    vec4 b = sceneTexel(param_1);
    precise vec2 _81 = p - a.xy;
    vec2 w = _81;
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
    precise float _125 = 1.0 - _124;
    float cosH = _125;
    float ax = abs(x);
    precise float _132 = cosH * ax;
    float lhs = _132;
    precise float _137 = k * y;
    precise float _138 = 1.0 - _137;
    precise float _139 = hc * _138;
    float rhs = _139;
    float d2;
    float sg;
    if (lhs > rhs)
    {
        precise float _148 = ax - hc;
        precise float _151 = y - ye;
        vec2 v = vec2(_148, _151);
        precise float _158 = v.x * v.x;
        precise float _163 = v.y * v.y;
        precise float _164 = _158 + _163;
        d2 = _164;
        float fe = floor(b.w / 3.0);
        float _175;
        if (x > 0.0)
        {
            _175 = fe - 1.0;
        }
        else
        {
            _175 = (b.w - (3.0 * fe)) - 1.0;
        }
        float f = _175;
        float _191;
        if (f != 0.0)
        {
            _191 = f;
        }
        else
        {
            _191 = (((cosH * v.y) - ((k * hc) * v.x)) > 0.0) ? (-1.0) : 1.0;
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
        precise float _226 = 2.0 * y;
        precise float _227 = _223 - _226;
        precise float _229 = 2.0 * k;
        precise float _231 = _229 * y;
        precise float _232 = 1.0 - _231;
        precise float _235 = k * k;
        precise float _237 = _235 * r2;
        precise float _238 = _232 + _237;
        precise float _241 = 1.0 + sqrt(max(0.0, _238));
        precise float _242 = _227 / _241;
        float sd = _242;
        precise float _245 = sd * sd;
        d2 = _245;
        sg = (sd < 0.0) ? (-1.0) : 1.0;
    }
    if (sg > 0.0)
    {
        pos = min(pos, d2);
    }
    else
    {
        neg = min(neg, d2);
    }
}

bool profileInside(vec2 p, int segBase, int count)
{
    bool inside = false;
    for (int j = 0; j < count; j++)
    {
        int param = segBase + (2 * j);
        vec4 a = sceneTexel(param);
        int param_1 = (segBase + (2 * j)) + 1;
        vec4 b = sceneTexel(param_1);
        vec2 n = vec2(-a.w, a.z);
        vec2 pa = (a.xy - (a.zw * b.y)) + (n * b.z);
        vec2 pb = (a.xy + (a.zw * b.y)) + (n * b.z);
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
        if (k == 0.0)
        {
            continue;
        }
        vec2 w = p - a.xy;
        float x = dot(w, a.zw);
        float y = (a.z * w.y) - (a.w * w.x);
        float r2 = (x * x) + (y * y);
        float sd = ((k * r2) - (2.0 * y)) / (1.0 + sqrt(max(0.0, (1.0 - ((2.0 * k) * y)) + ((k * k) * r2))));
        bool _427 = (k * sd) < 0.0;
        bool _437;
        if (_427)
        {
            _437 = (k * (b.z - y)) > 0.0;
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

float sdProfile(vec2 p, vec4 g, vec4 n, vec4 l)
{
    float pos = 1000000015047466219876688855040.0;
    float neg = 1000000015047466219876688855040.0;
    int segBase = int(n.z);
    vec2 c = floor((p - g.xy) / vec2(g.z));
    bool _466 = c.x >= 0.0;
    bool _472;
    if (_466)
    {
        _472 = c.y >= 0.0;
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
        vec4 cell = sceneTexel(param);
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
            vec4 q = sceneTexel(param_1);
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
            vec2 param_2 = p;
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
        int param_6 = nodeBase;
        vec4 h = sceneTexel(param_6);
        bool _611 = nodeCount > 0;
        bool _623;
        if (_611)
        {
            _623 = abs(p.x - h.y) <= h.w;
        }
        else
        {
            _623 = _611;
        }
        bool _635;
        if (_623)
        {
            _635 = abs(p.y - h.z) <= h.w;
        }
        else
        {
            _635 = _623;
        }
        bool tree = _635;
        vec2 cc = clamp(c, vec2(0.0), n.xy - vec2(1.0));
        int _646;
        if (tree)
        {
            int param_7 = (int(n.w) + (int(cc.y) * int(n.x))) + int(cc.x);
            _646 = int(sceneTexel(param_7).z);
        }
        else
        {
            _646 = 0;
        }
        int seg = _646;
        int second = -1;
        int i = 0;
        int _675;
        if (tree)
        {
            _675 = 1 + (3 * nodeCount);
        }
        else
        {
            _675 = count_1;
        }
        int steps = _675;
        int _712;
        int _721;
        int _806;
        for (int it = 0; it < steps; it++)
        {
            if (seg >= 0)
            {
                vec2 param_8 = p;
                int param_9 = segBase + (2 * seg);
                float param_10 = pos;
                float param_11 = neg;
                profileSeg(param_8, param_9, param_10, param_11);
                pos = param_10;
                neg = param_11;
                if (tree)
                {
                    _712 = second;
                }
                else
                {
                    if ((seg + 1) < count_1)
                    {
                        _721 = seg + 1;
                    }
                    else
                    {
                        _721 = -1;
                    }
                    _712 = _721;
                }
                seg = _712;
                second = -1;
                continue;
            }
            if ((!tree) || (i >= nodeCount))
            {
                break;
            }
            int param_12 = (nodeBase + 1) + (2 * i);
            vec4 a = sceneTexel(param_12);
            int param_13 = (nodeBase + 2) + (2 * i);
            vec4 b = sceneTexel(param_13);
            precise vec2 _759 = a.xy - p;
            precise vec2 _763 = p - a.zw;
            vec2 e_1 = max(max(_759, _763), vec2(0.0));
            precise float _772 = e_1.x * e_1.x;
            precise float _777 = e_1.y * e_1.y;
            precise float _778 = _772 + _777;
            float be = _778;
            precise float _785 = min(pos, neg) * h.x;
            float bound = _785;
            if (be > bound)
            {
                i = int(b.x);
                continue;
            }
            if (b.y > 0.0)
            {
                seg = int(b.z);
                if (b.y > 1.0)
                {
                    _806 = int(b.w);
                }
                else
                {
                    _806 = -1;
                }
                second = _806;
                i = int(b.x);
            }
            else
            {
                i++;
            }
        }
    }
    float best = min(pos, neg);
    float sg = (pos < neg) ? 1.0 : (-1.0);
    if (abs(pos - neg) <= ((1.9999999494757503271102905273438e-05 * best) + l.y))
    {
        vec2 param_14 = p;
        int param_15 = segBase;
        int param_16 = int(g.w);
        sg = profileInside(param_14, param_15, param_16) ? (-1.0) : 1.0;
    }
    return sg * sqrt(best);
}

float sdExtrude(vec3 q, float h, vec4 g, vec4 n, vec4 l)
{
    vec2 param = q.xy;
    vec4 param_1 = g;
    vec4 param_2 = n;
    vec4 param_3 = l;
    float d = sdProfile(param, param_1, param_2, param_3);
    vec2 w = vec2(d, abs(q.z) - h);
    return min(max(w.x, w.y), 0.0) + length(max(w, vec2(0.0)));
}

void main()
{
    vec3 param = vq;
    float param_1 = 1.0;
    vec4 param_2 = vg;
    vec4 param_3 = vn;
    vec4 param_4 = vl;
    o = vec4(sdExtrude(param, param_1, param_2, param_3, param_4));
}

