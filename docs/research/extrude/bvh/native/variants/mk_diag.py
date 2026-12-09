import sys
s=open(sys.argv[1],encoding='utf-8').read()
def rep(old,new,count=1):
    global s
    assert s.count(old)==count,(old,s.count(old))
    s=s.replace(old,new)
rep('    const string ExtrudeLib = """','    public static int DiagCounter;\n\n    const string ExtrudeLib = """')
rep('        #extension GL_EXT_control_flow_attributes : require\n','''        #extension GL_EXT_control_flow_attributes : require
        #define DIAG {{DiagCounter}}
        float cSeg = 0.0, cNode = 0.0, cPar = 0.0, cStep = 0.0, cHit = 0.0, cFar = 0.0, cGrid = 0.0, cMarch = 0.0; int segSite = 0; bool inMarch = false;
        #define DIAGOUT if (DIAG > 0) { int dk = DIAG % 10; float dv = dk == 1 ? cSeg : dk == 2 ? cNode : dk == 3 ? cPar : dk == 4 ? cStep : dk == 5 ? cHit : dk == 6 ? cFar : dk == 7 ? cGrid : dk == 8 ? cMarch : floor(gl_FragCoord.x) + 1600.0 * floor(gl_FragCoord.y); if (gl_FragCoord.y > 898.9) dv = float(DIAG); outColor = vec4(mod(dv, 256.0), mod(floor(dv / 256.0), 256.0), floor(dv / 65536.0), 255.0) / 255.0; GB(vec4(0.0, 0.0, 0.0, -2.0), vec4(0.0)); }
''')
rep('        void profileSeg(vec2 p, int t, inout float pos, inout float neg)\n        {\n','        void profileSeg(vec2 p, int t, inout float pos, inout float neg)\n        {\n            cSeg += 1.0;\n            if (segSite == 1) cGrid += 1.0; else cFar += 1.0;\n            if (inMarch) cMarch += 1.0;\n')
rep('                int start = int(cell.x), count = int(cell.y), listBase = int(l.x);\n','                int start = int(cell.x), count = int(cell.y), listBase = int(l.x);\n                segSite = 1;\n')
rep('                int count = int(g.w), nodeCount','                segSite = 2;\n                int count = int(g.w), nodeCount')
loop='                    while (i < nodeCount)\n                    {\n' if '                    while (i < nodeCount)\n' in s else '                    for (int i = 0; i < nodeCount; i++)\n                    {\n'
rep(loop,loop+'                        cNode += 1.0;\n')
rep(r'var key = dataRows + "\n"',r'var key = DiagCounter + "\n" + dataRows + "\n"')
rep('nodeCount = int(l.w), nodeBase','nodeCount = DIAG >= 10 ? 0 : int(l.w), nodeBase')
rep('sg = profileInside(p, segBase, int(g.w)) ? -1.0 : 1.0;','{ cPar += 1.0; sg = profileInside(p, segBase, int(g.w)) ? -1.0 : 1.0; }')
a=s.index('        void main()\n'); b=s.index('            GB(vec4(p, 1.0), vec4(n, 0.0));\n        }',a)
m=s[a:b]
assert m.count('discard;')==4 and m.count('return;')==2
m=m.replace('; return; }','; DIAGOUT; return; }').replace('discard;','{ DIAGOUT; return; }')
m=m.replace('            for (int i = 0; i < 256; i++)\n            {\n','            inMarch = true;\n            for (int i = 0; i < 256; i++)\n            {\n                cStep += 1.0;\n')
assert m.count('if (d < eps) { hit = true; break; }')==1
m=m.replace('if (d < eps) { hit = true; break; }','if (d < eps) { hit = true; cHit = 1.0; break; }')
m=m.replace('            // Selection band: just outside','            inMarch = false;\n            // Selection band: just outside')
assert 'inMarch = false' in m
assert 'cStep += 1.0' in m
s=s[:a]+m+'            GB(vec4(p, 1.0), vec4(n, 0.0));\n            DIAGOUT;\n        }'+s[b+len('            GB(vec4(p, 1.0), vec4(n, 0.0));\n        }'):]
open(sys.argv[2],'w',encoding='utf-8',newline='\n').write(s)
print('ok')
