using UnityEditor;
using UnityEngine;

namespace PhotonVR.Editor
{
    public static partial class SpatialEnvironmentBuilder
    {
        private static GameObject BuildMars()
        {
            var root = new GameObject("Env_Mars");
            var shader = Shader.Find("PhotonVR/SpatialEnvMars");
            const string ridge = EnvTexDir + "/Mars_Jezero.jpg", grit = EnvTexDir + "/Mars_Dust.jpg";
            ConfigureTexImporter(ridge, false, true, 8192, 2, true, androidMaxSize: 4096);
            ConfigureTexImporter(grit, false, true, 1024, 8, false, androidMaxSize: 1024);
            void Batch(string name, Mesh mesh, int mode)
            {
                var mat = CreateEnvMat("Mat_Mars_" + name + ".mat", shader, 2000);
                mat.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(ridge));
                mat.SetTexture("_Dust", AssetDatabase.LoadAssetAtPath<Texture2D>(grit));
                mat.SetFloat("_Mode", mode);
                mat.SetFloat("_Cull", mode == 0 ? 1 : 2);
                mat.SetFloat("_EnvAlpha", 1);
                mat.SetFloat("_Exposure", 0.68f);
                EditorUtility.SetDirty(mat);
                CreateMeshChild(name, root.transform, mode == 0 ? Vector3.up*1.35f : Vector3.zero, Quaternion.identity,
                    SaveOrUpdateMesh("Mesh_Mars_" + name + ".asset", mesh), mat);
            }
            Batch("SkyDome", CreateSkySphereMesh(56,48,26), 0);
            var ground = new MeshBuilder();
            var rocks = new MeshBuilder();
            var station = new MeshBuilder();
            var random = new System.Random(26699);
            float Rand() => (float)random.NextDouble();
            float Height(float x, float z) => .07f * Mathf.Sin(x*1.61f+z*.8f) * Mathf.Cos(z*1.13f) + .017f*Mathf.Sin(z*4+x*2);
            const int n = 72;
            const float step = .095f * 160f / n;
            var shade = new float[n+1,n+1];
            void Shadow(Vector3 pos, float radius, float weight)
            {
                int x = Mathf.RoundToInt(pos.x/step)+n/2, z = Mathf.RoundToInt(pos.z/step)+n/2;
                int reach = Mathf.CeilToInt(radius*1.7f/step);
                for (int i=Mathf.Max(0,x-reach); i<=Mathf.Min(n,x+reach); i++)
                for (int j=Mathf.Max(0,z-reach); j<=Mathf.Min(n,z+reach); j++)
                {
                    float dist = ((x-i)*(x-i)+(z-j)*(z-j))*step*step/(radius*radius);
                    shade[i,j] = Mathf.Max(shade[i,j],weight*Mathf.Clamp01(1.2f-.54f*dist));
                }
            }
            // Convex chipped stones with independent profiles and baked contact/solar shadows.
            void Stone(Vector3 p, float r)
            {
                float h = r*(.45f+Rand()*.67f), stretch = .5f+Rand()*.52f;
                p.y = Height(p.x,p.z)-.035f;
                float tone = .07f+Rand()*.19f;
                var tint = new Color(tone,tone*(.44f+Rand()*.26f),tone*.38f);
                Vector3 tip = p + new Vector3((Rand()-.5f)*r*.6f,h,(Rand()-.5f)*r*.4f);
                var ring = new Vector3[7]; var rim = new Vector3[7];
                for (int j=0;j<7;j++)
                {
                    float a = (j+.32f*Rand())*Mathf.PI*2/7;
                    var radial = new Vector3(Mathf.Cos(a),0,Mathf.Sin(a)*stretch)*r*(.78f+.34f*Rand());
                    ring[j]=p+radial-Vector3.up*.06f;
                    rim[j]=p+radial*(.58f+Rand()*.29f)+Vector3.up*h*(.53f+Rand()*.42f);
                }
                // Share displaced midpoints between adjacent facets to keep the silhouette closed.
                Vector3 Chip(Vector3 a, Vector3 b)
                {
                    Vector3 m=(a+b)*.5f;
                    float grit=Mathf.PerlinNoise(m.x*13+m.y*6+25,m.z*9+21);
                    return m+(m-p-Vector3.up*h*.32f).normalized*(grit-.38f)*Vector3.Distance(a,b)*.38f;
                }
                void Face(Vector3 a, Vector3 b, Vector3 c, int depth)
                {
                    if (depth>0)
                    {
                        Vector3 ab=Chip(a,b), bc=Chip(b,c), ca=Chip(c,a);
                        Face(a,ab,ca,depth-1); Face(ab,b,bc,depth-1);
                        Face(ca,bc,c,depth-1); Face(ab,bc,ca,depth-1);
                        return;
                    }
                    Vector3 normal = Vector3.Cross(b-a,c-a).normalized;
                    int V(Vector3 q)
                    {
                        float light = Mathf.Lerp(.36f,1.07f,Mathf.Clamp01((q.y-p.y)/h));
                        return rocks.AddVertex(q,normal,new Vector2(q.x+.68f*q.y,q.z+q.y)*1.5f,tint.r*light,tint.g*light,tint.b*light);
                    }
                    rocks.AddTri(V(a),V(b),V(c));
                }
                for (int j=0;j<7;j++)
                {
                    int k=(j+1)%7;
                    int depth = r>.36f ? 2 : 0;
                    Face(ring[j],rim[j],ring[k],depth); Face(ring[k],rim[j],rim[k],depth); Face(rim[j],tip,rim[k],depth);
                }
                Shadow(p,r*.9f,.91f);
                Shadow(p+new Vector3(.89f,0,-.69f)*h,r*.71f,.72f);
            }
            for (int j=0;j<560;j++)
            {
                float a=Rand()*Mathf.PI*2, d=.62f+Rand()*6.3f;
                float r=.043f+.24f*Mathf.Pow(Rand(),6);
                Stone(new Vector3(Mathf.Sin(a)*d,0,Mathf.Cos(a)*d),r);
            }
            Stone(new Vector3(-2.42f,0,3.48f),.89f);
            Stone(new Vector3(1.83f,0,2.5f),.52f);
            Stone(new Vector3(-1.31f,0,1.97f),.42f);
            // A small original field instrument gives the eye a fixed scale at the edge of the view.
            var white=new Color(.52f,.50f,.44f); var dark=new Color(.042f,.053f,.066f); var copper=new Color(.85f,.28f,.045f);
            var site = new Vector3(3.62f,0,3.83f);
            void Part(Vector3 center, Vector3 size, Quaternion rotation, Color tint)
            {
                station.AddTintedBox(center,size,rotation,tint);
            }
            void Rod(Vector3 a, Vector3 b, float width, Color tint)
            {
                Part((a+b)/2,new Vector3(width,width,(a-b).magnitude),Quaternion.FromToRotation(Vector3.forward,b-a),tint);
            }
            for (int j=0;j<3;j++)
            {
                var foot=site+Quaternion.Euler(0,120*j,0)*Vector3.forward*.65f;
                foot.y=Height(foot.x,foot.z);
                Rod(foot,site+Vector3.up*.77f,.046f,white);
                Rod(foot,site+Vector3.up*.37f,.021f,dark);
                Part(foot,new Vector3(.2f,.07f,.17f),Quaternion.identity,dark);
                Shadow(foot,.19f,.81f);
            }
            Part(site+Vector3.up*.72f,new Vector3(.63f,.28f,.48f),Quaternion.identity,copper);
            Part(site+Vector3.up*.88f,new Vector3(.67f,.055f,.5f),Quaternion.identity,white);
            Rod(site+Vector3.up*.87f,site+Vector3.up*1.93f,.075f,white);
            Rod(site+Vector3.up*.88f+Vector3.left*.17f,site+Vector3.up*2.22f+Vector3.left*.17f,.014f,dark);
            for(int j=0;j<3;j++) Part(site+Vector3.up*(1.12f+.3f*j),new Vector3(.096f,.047f,.096f),Quaternion.identity,dark);
            var head=site+Vector3.up*1.91f;
            var yaw=Quaternion.Euler(0,26,0);
            Part(head,new Vector3(.47f,.19f,.24f),yaw,white);
            for(int j=-1;j<=1;j+=2) Part(head+yaw*new Vector3(j*.13f,0,-.127f),new Vector3(.107f,.105f,.051f),yaw,dark);
            var tilt=Quaternion.Euler(-23,18,0);
            var panel=site+new Vector3(.93f,.79f,0);
            Part(panel,new Vector3(1.31f,.046f,.85f),tilt,white);
            for (int j=0;j<10;j++) for (int k=0;k<6;k++)
                Part(panel+tilt*new Vector3((j-4.5f)*.127f,.028f,(k-2.5f)*.135f),new Vector3(.121f,.012f,.13f),tilt,new Color(.026f,.046f,.109f));
            // Heat shield panels, radiator fins, cable loom and recessed stereo optics.
            for(int j=-1;j<=1;j+=2)
            {
                Part(site+new Vector3(j*.274f,.73f,-.248f),new Vector3(.044f,.29f,.04f),Quaternion.identity,white);
                Part(site+new Vector3(j*.168f,.719f,-.25f),new Vector3(.13f,.18f,.018f),Quaternion.identity,dark);
                for(int t=0;t<7;t++) Part(site+new Vector3(j*.168f,.65f+t*.022f,-.262f),new Vector3(.134f,.009f,.023f),Quaternion.identity,white);
                for(int t=0;t<3;t++) Part(head+yaw*new Vector3(j*.13f,0,-.16f-t*.021f),new Vector3(.091f-t*.016f,.091f-t*.016f,.023f),yaw,t==0 ? copper : t==1 ? dark : new Color(.04f,.1f,.16f));
                Rod(site+new Vector3(j*.26f,.89f,0),site+Vector3.up*1.26f,.018f,dark);
                Rod(site+new Vector3(.3f,.66f,0),panel+tilt*new Vector3(0,-.032f,.34f*j),.033f,dark);
            }
            for (int j=0;j<23;j++)
            {
                float y=.9f+.042f*j;
                Rod(site+new Vector3(.056f,y,-.052f),site+new Vector3(.056f,y+.042f,-.052f),.015f,j%6==0 ? copper : dark);
            }
            Shadow(site+Vector3.right*.56f,.73f,.67f);
            for(int i=0;i<=n;i++) for(int j=0;j<=n;j++)
            {
                float x=(i-n/2)*step, z=(j-n/2)*step;
                float light = .9f+.085f*Mathf.Sin(x*2-z*.45f)+.02f*Rand();
                int t=ground.AddVertex(new Vector3(x,Height(x,z),z),Vector3.up,Vector2.zero,light*(1-shade[i,j]));
                if (i==0 || j==0) continue;
                ground.AddTri(t-n-2,t-n-1,t); ground.AddTri(t-n-2,t,t-1);
            }
            Batch("Regolith",ground.Build("Regolith"),1);
            Batch("Basalt",rocks.Build("Basalt"),2);
            Batch("Station",station.Build("Station"),3);
            return root;
        }
    }
}
