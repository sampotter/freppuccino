                int count = int(g.w), nodeCount = int(l.w), nodeBase = int(l.z);
                vec4 h = nodeCount > 0 ? sceneTexel(nodeBase) : vec4(0.0);
                if (nodeCount > 0 && abs(p.x - h.y) <= h.w && abs(p.y - h.z) <= h.w)
                {
                    vec2 cc = clamp(c, vec2(0.0), n.xy - 1.0);
                    int seg = int(sceneTexel(int(n.w) + int(cc.y) * int(n.x) + int(cc.x)).z);
                    int second = -1, i = 0;
                    for (int it = 0; it <= 3 * nodeCount; it++)
                    {
                        if (seg >= 0)
                        {
                            profileSeg(p, segBase + 2 * seg, pos, neg);
                            seg = second;
                            second = -1;
                            continue;
                        }
                        if (i >= nodeCount) break;
                        vec4 a = sceneTexel(nodeBase + 1 + 2 * i), b = sceneTexel(nodeBase + 2 + 2 * i);
                        precise vec2 e = max(max(a.xy - p, p - a.zw), 0.0);
                        precise float be = e.x * e.x + e.y * e.y, bound = min(pos, neg) * h.x;
                        if (be > bound) { i = int(b.x); continue; }
                        if (b.y > 0.0)
                        {
                            seg = int(b.z);
                            second = b.y > 1.0 ? int(b.w) : -1;
                            i = int(b.x);
                        }
                        else i++;
                    }
                }
                else
                    for (int j = 0; j < count; j++) profileSeg(p, segBase + 2 * j, pos, neg);
            }
