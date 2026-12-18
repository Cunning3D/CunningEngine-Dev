#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Splines.Extension;
using UnityEngine;
using UnityEngine.Splines;
using Unity.Mathematics;
using Object = UnityEngine.Object;

namespace Unity.Splines.Examples
{
    public static class RoadDivisionValidation
    {
        [MenuItem("Tools/Cunning/Roads/Enable Lane Expansion on Selected Roads")]
        public static void EnableSelected()
        {
            foreach(var go in Selection.gameObjects)
            {
                var road=go.GetComponent<LoftRoadBehaviour>();
                if(road==null)continue;
                Undo.RecordObject(road,"Enable lane expansion");
                foreach(var data in road.RoadExtensionDatas)
                {
                    if(data.roadTypeEnum==RoadType.GreenBelt_Define)continue;
                    if(data.division==null)data.division=new RoadDivisionSettings();
                    data.division.enabled=true;
                    data.inOffset=.32f;data.outOffset=.32f;
                    data.inCurve=AnimationCurve.EaseInOut(0,0,1,1);
                    data.outCurve=AnimationCurve.EaseInOut(0,0,1,1);
                }
                road.LoftAllRoads();EditorUtility.SetDirty(road);
            }
            SceneView.RepaintAll();
        }

        [MenuItem("Tools/Cunning/Roads/Validate and Capture Lane Expansion")]
        public static void Run()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var owned = new List<Object>();
            int checks = 0;
            void Check(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException(message); }
            try
            {
                Material asphalt = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
                asphalt.SetColor("_BaseColor", new Color(.17f, .19f, .21f)); owned.Add(asphalt);
                for (int mode = 0; mode < 2; mode++)
                for (int n = 2; n <= 3; n++)
                {
                    var go = new GameObject(n + " to " + (n + 1) + " lane expansion");
                    go.SetActive(false); UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, scene);
                    var container = go.AddComponent<SplineContainer>();
                    float z = 66 - (mode * 2 + n - 2) * 44;
                    var spline = new Spline();
                    spline.Add(new BezierKnot(new float3(-75,0,z), new float3(-50,0,0), new float3(50,0,0), quaternion.identity), TangentMode.Broken);
                    spline.Add(new BezierKnot(new float3(75,0,z), new float3(-50,0,0), new float3(50,0,0), quaternion.identity), TangentMode.Broken);
                    container.Spline = spline;
                    go.AddComponent<MeshRenderer>().sharedMaterial = asphalt;
                    var road = go.AddComponent<LoftRoadBehaviour>(); road.Container = container;
                    var data = new LoftRoadExtensionData {
                        leftLaneCount=n, rightLaneCount=n, width=new SplineData<float>{DefaultValue=30},
                        laneWidth=new SplineData<float>{DefaultValue=3.5f},
                        leftSidewalkWidth=new SplineData<float>{DefaultValue=2}, rightSidewalkWidth=new SplineData<float>{DefaultValue=2},
                        greenBeltWidth=new SplineData<float>{DefaultValue=0},
                        inOffset=.32f, outOffset=.32f, inCurve=AnimationCurve.EaseInOut(0,0,1,1), outCurve=AnimationCurve.EaseInOut(0,0,1,1),
                        division=new RoadDivisionSettings{enabled=true,divider=(RoadDividerKind)mode,islandWidthRatio=1,sideClearanceRatio=.05f,islandSetback=.075f}
                    };
                    const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
                    typeof(LoftRoadBehaviour).GetField("m_RoadDatas",flags).SetValue(road,new List<LoftRoadExtensionData>{data});
                    typeof(LoftRoadBehaviour).GetField("m_SegmentUnitLength",flags).SetValue(road,1f);
                    go.SetActive(true); road.LoftAllRoads();
                    var layout=new RoadDivisionLayout(data);
                    if(data.division.HasIsland)
                    {
                        var body=layout.Island(.5f);var guide=layout.GuideBounds(.5f);
                        Check(Mathf.Abs(body.y-body.x-layout.LaneWidth)<.0001f,"Island body ratio mismatch.");
                        for(int k=0;k<=50;k++)
                        {
                            float t=k/50f;
                            var entry=layout.GuideBounds(layout.EntryLength*t);
                            var exit=layout.GuideBounds(1-layout.ExitLength+layout.ExitLength*t);
                            Check(Mathf.Abs(entry.y-guide.y)<.0001f,"Entry fixed side moved toward the center.");
                            Check(Mathf.Abs(exit.x-guide.x)<.0001f,"Exit fixed side moved toward the center.");
                        }
                        var first=layout.GuideBounds(0);var last=layout.GuideBounds(1);
                        Check(Mathf.Abs(first.x-guide.y)<.0001f,"Entry did not close against its fixed side.");
                        Check(Mathf.Abs(last.y-guide.x)<.0001f,"Exit did not close against its fixed side.");
                        Check(Mathf.Abs(body.x-guide.x-layout.LaneWidth*.05f)<.0001f,"Left clearance mismatch.");
                        Check(Mathf.Abs(guide.y-body.y-layout.LaneWidth*.05f)<.0001f,"Right clearance mismatch.");
                    }
                    foreach(float end in new[]{0f,1f})
                    {
                        var nose=layout.GuideBounds(end);
                        Check(Mathf.Abs(nose.y-nose.x)<.0001f,"Yellow guide boundaries remain open at a road mouth.");
                    }
                    foreach(bool right in new[]{false,true})
                    {
                        var tip=layout.PocketBounds(right,layout.Birth(right));
                        var mouth=layout.PocketBounds(right,right?1:0);
                        Check(Mathf.Abs(tip.y-tip.x)<.0001f,"Pocket boundaries do not converge.");
                        Check(Mathf.Abs(mouth.y-mouth.x-layout.LaneWidth)<.0001f,"Pocket mouth width mismatch.");
                    }
                    for(int i=0;i<=100;i++)
                    {
                        float u=i/100f; var b=layout.Island(u);
                        var envelope=layout.GuideBounds(u);
                        foreach(bool right in new[]{false,true})
                        for(int lane=0;lane<n;lane++)
                        {
                            var bounds=layout.ThroughBounds(right,lane,u);
                            Check(bounds.y-bounds.x>=layout.LaneWidth-.0001f,"A through lane was narrowed below full width.");
                            Check(right?bounds.x>=envelope.y-.0001f:bounds.y<=envelope.x+.0001f,"A through lane overlaps yellow guide area.");
                        }
                        Check(data.division.HasIsland ? b.x <= b.y : b.x == b.y,"Divider boundaries are incorrect.");
                        Check(b.x > -layout.Width*.5f && b.y < layout.Width*.5f,"Island left the road.");
                        for(int lane=0;lane<n;lane++)
                        {
                            Check(layout.ThroughCenter(false,lane,u) < b.x,"Left through lane entered island.");
                            Check(layout.ThroughCenter(true,lane,u) > b.y,"Right through lane entered island.");
                        }
                    }
                    var lanes=(System.Collections.IEnumerable)typeof(LoftRoadBehaviour).GetField("m_LaneMeshDataList",flags).GetValue(road);
                    int leftStart=0,rightStart=0,leftEnd=0,rightEnd=0;
                    foreach(object lane in lanes)
                    {
                        var type=lane.GetType();
                        var points=(List<Vector3>)type.GetField("points").GetValue(lane);
                        bool right=(bool)type.GetField("isRightLane").GetValue(lane);
                        int id=(int)type.GetField("localLaneIndex").GetValue(lane);
                        if(id==n || id==2*n+1)
                        {
                            var left=(List<Vector3>)type.GetField("leftBoundaryPoints").GetValue(lane);
                            var edge=(List<Vector3>)type.GetField("rightBoundaryPoints").GetValue(lane);
                            int tip=right?0:points.Count-1;
                            Check(Vector3.Distance(left[tip],edge[tip])<.001f,"Generated pocket has an open tip.");
                        }
                        if(Mathf.Abs(points[0].x+75)<.01f) { if(right)rightStart++; else leftStart++; }
                        if(Mathf.Abs(points[points.Count-1].x-75)<.01f) { if(right)rightEnd++; else leftEnd++; }
                    }
                    Check(leftStart==n+1 && rightStart==n && leftEnd==n && rightEnd==n+1,"Generated lane endpoint counts are incorrect.");
                    string initial=RoadGeometryBenchmark.MeshSignature(go);
                    road.LoftAllRoads();
                    Check(initial==RoadGeometryBenchmark.MeshSignature(go),"Repeated refresh changed geometry.");
                    data.division.sourceStart=.2f;data.division.sourceEnd=.8f;
                    var sliced=new RoadDivisionLayout(data);var actual=sliced.Island(.25f);
                    data.division.sourceStart=0;data.division.sourceEnd=1;
                    Check(Vector2.Distance(actual,new RoadDivisionLayout(data).Island(.35f))<.0001f,"Splitting changed the shape domain.");
                    Check(go.GetComponentsInChildren<MeshFilter>().Length>0,"No actual road mesh generated.");
                }
                var cameraObject=new GameObject("Lane expansion capture");
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(cameraObject,scene);
                var camera=cameraObject.AddComponent<Camera>();
                camera.transform.position=new Vector3(0,150,0);camera.transform.rotation=Quaternion.Euler(90,0,0);
                camera.orthographic=true;camera.orthographicSize=90;camera.aspect=1.1f;
                camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.075f,.085f,.095f);
                camera.overrideSceneCullingMask=EditorSceneManager.GetSceneCullingMask(scene);
                var rt=new RenderTexture(1800,1600,24);owned.Add(rt);camera.targetTexture=rt;
                var previous=RenderTexture.active;
                try
                {
                    camera.Render();RenderTexture.active=rt;
                    var image=new Texture2D(1800,1600,TextureFormat.RGB24,false);owned.Add(image);
                    image.ReadPixels(new Rect(0,0,1800,1600),0,0);image.Apply();
                    Directory.CreateDirectory("Logs");File.WriteAllBytes("Logs/road-lane-expansion.png",image.EncodeToPNG());
                }
                finally {RenderTexture.active=previous;camera.targetTexture=null;}
                camera.transform.position=new Vector3(0,150,66);
                camera.orthographicSize=22;camera.aspect=3.75f;
                var closeTarget=new RenderTexture(2400,640,24){antiAliasing=4};owned.Add(closeTarget);camera.targetTexture=closeTarget;
                previous=RenderTexture.active;
                try
                {
                    camera.Render();RenderTexture.active=closeTarget;
                    var closeImage=new Texture2D(2400,640,TextureFormat.RGB24,false);owned.Add(closeImage);
                    closeImage.ReadPixels(new Rect(0,0,2400,640),0,0);closeImage.Apply();
                    File.WriteAllBytes("Logs/road-lane-expansion-clearance.png",closeImage.EncodeToPNG());
                }
                finally {RenderTexture.active=previous;camera.targetTexture=null;}
                File.WriteAllText("Logs/road-lane-expansion-validation.json",JsonUtility.ToJson(new Report{utc=DateTime.UtcNow.ToString("O"),checks=checks,passed=true},true));
                Debug.Log("Lane expansion validation passed: "+checks+" checks. Capture: Logs/road-lane-expansion.png");
            }
            finally {EditorSceneManager.ClosePreviewScene(scene);foreach(var item in owned)if(item)Object.DestroyImmediate(item);}
        }
        [Serializable] class Report {public string utc;public int checks;public bool passed;}
    }
}
#endif
