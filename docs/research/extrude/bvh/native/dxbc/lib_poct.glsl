#version 450
layout(set = 0, binding = 1) uniform sampler2D sceneData;
layout(location = 0) in vec4 vg; layout(location = 1) in vec4 vn; layout(location = 2) in vec4 vl; layout(location = 3) in vec3 vq;
layout(location = 0) out vec4 o;

        vec4 sceneTexel(int i) { return texelFetch(sceneData, ivec2(i & 1023, i >> 10), 0); }
        void profileSeg(vec2 p, int t, inout float pos, inout float neg)
        {
            vec4 a = sceneTexel(t), b = sceneTexel(t + 1);
            precise vec2 w = p - a.xy;
            precise float x = w.x * a.z + w.y * a.w, y = a.z * w.y - a.w * w.x;
            float k = b.x, hc = b.y, ye = b.z;
            precise float cosH = 1.0 - k * ye;
            float ax = abs(x);
            precise float lhs = cosH * ax, rhs = hc * (1.0 - k * y);
            precise float d2;
            float sg;
            if (lhs > rhs)
            {
                precise vec2 v = vec2(ax - hc, y - ye);
                d2 = v.x * v.x + v.y * v.y;
                float fe = floor(b.w / 3.0);
                float f = x > 0.0 ? fe - 1.0 : b.w - 3.0 * fe - 1.0;
                sg = f != 0.0 ? f : (cosH * v.y - k * hc * v.x > 0.0 ? -1.0 : 1.0);
            }
            else
            {
                precise float r2 = x * x + y * y;
                precise float sd = (k * r2 - 2.0 * y) / (1.0 + sqrt(max(0.0, 1.0 - 2.0 * k * y + k * k * r2)));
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
                    int i = 0;
                    while (i < nodeCount)
                    {
                        vec4 a = sceneTexel(nodeBase + 1 + 2 * i), b = sceneTexel(nodeBase + 2 + 2 * i);
                        precise vec2 e = max(max(a.xy - p, p - a.zw), 0.0);
                        precise float be = e.x * e.x + e.y * e.y, bound = min(pos, neg) * h.x;
                        if (be > bound) { i = int(b.x); continue; }
                        if (b.y > 0.0)
                        {
                            profileSeg(p, segBase + 2 * int(b.z), pos, neg);
                            if (b.y > 1.0) profileSeg(p, segBase + 2 * int(b.w), pos, neg);
                            i = int(b.x);
                        }
                        else i++;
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
    
void main() { o = vec4(sdExtrude(vq, 1.0, vg, vn, vl)); }
