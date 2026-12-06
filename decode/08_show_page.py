"""08_show_page.py — build a self-contained HTML viewer for one 3D live show.

For a music_id it assembles the show (via 06 logic), exports the chara body model
with its dance animation to glTF, embeds everything as base64 data-URIs and writes
decode/out/show_<id>.html — open it in a browser (three.js loads from CDN).

Usage: python decode/08_show_page.py <music_id> [--model 3d_md_bodyXXXX_hq.unity3d]
       python decode/08_show_page.py 3203 --model 3d_md_body3001_hq.unity3d   (Mio Honda - Step!)
"""
import base64, csv, io, json, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import common
import importlib

model_tool = importlib.import_module("05_model") if False else None


def load_live_csv():
    rows = []
    for nm in ["3d_live.unity3d"] + common.find_names("3d_live_data%", 50):
        try:
            env = common.open_bundle(common.fetch(nm, quiet=True))
        except Exception:
            continue
        for o in env.objects:
            if o.type.name == "TextAsset":
                data = common.text_asset_bytes(o.read())
                for row in csv.DictReader(io.StringIO(data.decode("utf-8", "replace"))):
                    row["_src"] = nm
                    rows.append(row)
    return rows


def stage_texture_pngs(stage_bundle, limit=6):
    import UnityPy
    out = []
    env = common.open_bundle(common.fetch(stage_bundle, quiet=True))
    for o in env.objects:
        if o.type.name == "Texture2D":
            d = o.read()
            img = getattr(d, "image", None)
            if img is None:
                continue
            b = io.BytesIO()
            img.save(b, "PNG")
            out.append((d.m_Name, base64.b64encode(b.getvalue()).decode()))
            if len(out) >= limit:
                break
    return out


def main():
    if len(sys.argv) < 2:
        print(__doc__)
        return 1
    args = sys.argv[1:]
    music_id = args[0].strip()
    model_override = None
    if "--model" in args:
        i = args.index("--model")
        model_override = args[i + 1]

    rows = load_live_csv()
    row = next((r for r in rows if r.get("debug_music_data_id") == music_id), None)
    if row is None:
        print("no show row for", music_id)
        return 1

    # chara motion -> chara id -> body model bundle
    motion = row.get("chara_motion", "")
    digits = ""
    body_bundle = model_override or f"3d_md_body{digits}_hq.unity3d"

    # export model + dance animation (reuse 05_model via importlib)
    m05 = importlib.import_module("05_model")
    m05.export(body_bundle, anim_bundles=[f"3d_cutt_{motion}.unity3d"])
    stem = os.path.splitext(os.path.basename(body_bundle))[0]
    models_dir = common.ensure_out("models")
    gltf = json.load(open(os.path.join(models_dir, stem + ".gltf"), encoding="utf-8"))
    bin_b = open(os.path.join(models_dir, stem + ".bin"), "rb").read()
    gltf["buffers"][0]["uri"] = "data:application/octet-stream;base64," + \
        base64.b64encode(bin_b).decode()
    gltf_js = json.dumps(gltf)
    print(f"model embedded: {stem} ({len(gltf_js)//1024} KB json)")

    # stage textures (bg column)
    bg = (row.get("bg") or "").strip()
    texs = stage_texture_pngs(f"3d_stage_{bg}.unity3d") if bg else []
    print(f"stage textures embedded: {[t[0] for t in texs]}")

    # assembly table rows
    UVM = ["uvmovie%02d" % i for i in range(8)]
    table = []
    for col in ("cutt", "bg", "camera", "chara_motion", "post_effect",
                "live_light_cap", "live_bottom_m", "live_bottom_s") + tuple(UVM):
        v = (row.get(col) or "").strip()
        if v:
            table.append((col, v))

    from generated.cgss_generated import WEB_PREVIEW
    page = HTML_TEMPLATE
    page = page.replace("__THREE_MODULE_URL__", WEB_PREVIEW["three_module_url"])
    page = page.replace("__THREE_ADDONS_URL__", WEB_PREVIEW["three_addons_url"])
    page = page.replace("__GLTF_JSON__", gltf_js)
    page = page.replace("__MODEL_STEM__", stem)
    page = page.replace("__MUSIC_ID__", music_id)
    page = page.replace("__MOTION__", motion)
    page = page.replace("__TABLE_JSON__", json.dumps(table))
    page = page.replace("__TEX_JSON__", json.dumps(texs))
    page = page.replace("__SONG__", f"l/song_{music_id}.acb")
    page = page.replace("__BG__", bg)

    out = common.ensure_out()
    dst = os.path.join(out, f"show_{music_id}.html")
    open(dst, "w", encoding="utf-8").write(page)
    print("wrote", dst, f"({os.path.getsize(dst)/1e6:.1f} MB)")
    return 0


HTML_TEMPLATE = r"""<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8">
<title>CGSS live show check — music __MUSIC_ID__</title>
<style>
 :root{--bg:#0e1216;--panel:#171e24;--line:#2a343d;--fg:#d8e0e8;--dim:#8a97a3;--acc:#ff7a9c}
 *{box-sizing:border-box}
 body{margin:0;background:var(--bg);color:var(--fg);font:14px/1.5 "Segoe UI",system-ui,sans-serif;display:flex;height:100vh}
 #view{flex:1;position:relative}
 canvas{display:block}
 #side{width:380px;background:var(--panel);border-left:1px solid var(--line);padding:14px;overflow:auto}
 h1{font-size:15px;margin:0 0 4px;color:var(--acc)}
 .meta{color:var(--dim);font-size:12px;margin-bottom:10px}
 table{width:100%;border-collapse:collapse;font-size:12px}
 td{border-top:1px solid var(--line);padding:4px 6px}
 td:first-child{color:var(--dim);white-space:nowrap}
 .tex{margin-top:12px} .tex img{width:48%;border:1px solid var(--line);margin:2px;border-radius:4px}
 .bar{margin:10px 0;display:flex;gap:8px;align-items:center;flex-wrap:wrap}
 button{background:#232b33;color:var(--fg);border:1px solid var(--line);border-radius:6px;padding:6px 12px;cursor:pointer}
 button:hover{border-color:var(--acc)}
 input[type=range]{flex:1}
 #stats{position:absolute;top:8px;left:8px;background:rgba(0,0,0,.5);padding:6px 10px;border-radius:6px;font-size:12px;color:var(--dim)}
</style></head>
<body>
<div id="view"><div id="stats">loading…</div></div>
<div id="side">
 <h1>Live show check — music __MUSIC_ID__</h1>
 <div class="meta">motion: <span class="name">__MOTION__</span><br>song: <span class="name">__SONG__</span> (HCA — needs vgmstream to play)</div>
 <div class="bar">
   <button id="play">⏸ pause</button>
   <label style="font-size:12px;color:var(--dim)">speed</label>
   <input id="speed" type="range" min="0.1" max="2" step="0.05" value="1">
   <button id="wire">wireframe</button>
   <button id="skel">skeleton</button>
 </div>
 <table id="tbl"></table>
 <div class="tex"><div class="meta">stage textures (bg __BG__)</div><div id="texs"></div></div>
 <div class="meta" style="margin-top:10px">three.js loads from CDN — needs internet. drag=orbit, wheel=zoom.</div>
</div>
<script type="importmap">
{"imports":{"three":"__THREE_MODULE_URL__",
"three/addons/":"__THREE_ADDONS_URL__"}}
</script>
<script type="module">
import * as THREE from "three";
import {GLTFLoader} from "three/addons/loaders/GLTFLoader.js";
import {OrbitControls} from "three/addons/controls/OrbitControls.js";

const gltfJson = __GLTF_JSON__;
const table = __TABLE_JSON__;
const texs = __TEX_JSON__;

document.getElementById("tbl").innerHTML =
  table.map(([k,v])=>`<tr><td>${k}</td><td>${v}</td></tr>`).join("");
document.getElementById("texs").innerHTML =
  texs.map(([n,b64])=>`<img title="${n}" src="data:image/png;base64,${b64}">`).join("");

const view = document.getElementById("view");
const renderer = new THREE.WebGLRenderer({antialias:true});
renderer.setSize(view.clientWidth, view.clientHeight);
view.appendChild(renderer.domElement);
const scene = new THREE.Scene();
scene.background = new THREE.Color(0x0e1216);
const camera = new THREE.PerspectiveCamera(45, view.clientWidth/view.clientHeight, 0.1, 100);
camera.position.set(0, 1.4, 4);
const controls = new OrbitControls(camera, renderer.domElement);
controls.target.set(0, 1.0, 0);
scene.add(new THREE.AmbientLight(0xffffff, 1.2));
const dl = new THREE.DirectionalLight(0xffffff, 2.0); dl.position.set(2,4,3); scene.add(dl);

const loader = new GLTFLoader();
loader.parse(gltfJson, "", (gltf)=>{
  const model = gltf.scene;
  scene.add(model);
  const mixer = new THREE.AnimationMixer(model);
  const clips = gltf.animations || [];
  const action = clips.length ? mixer.clipAction(clips[0]) : null;
  if (action) action.play();
  const helper = new THREE.SkeletonHelper(model);
  helper.visible = false; scene.add(helper);
  const box = new THREE.Box3().setFromObject(model);
  const h = Math.max(0.001, box.max.y - box.min.y);
  camera.position.set(0, box.max.y*0.75, h*1.8);
  controls.target.set(0, h*0.55, 0);
  let playing = true, speed = 1;
  document.getElementById("play").onclick = e => {
    playing = !playing; e.target.textContent = playing ? "⏸ pause" : "▶ play"; };
  document.getElementById("speed").oninput = e => speed = +e.target.value;
  document.getElementById("wire").onclick = () => {
    model.traverse(o=>{ if(o.isMesh) o.material.wireframe = !o.material.wireframe; }); };
  document.getElementById("skel").onclick = () => helper.visible = !helper.visible;
  document.getElementById("stats").textContent =
    `bones: ${gltfJson.nodes.length} | anim clips: ${clips.length} | tracks: ${clips[0]?clips[0].tracks.length:0}`;
  const clock = new THREE.Clock();
  renderer.setAnimationLoop(()=>{
    mixer.update(clock.getDelta() * speed * (playing?1:0));
    controls.update(); renderer.render(scene, camera);
  });
}, (err)=>{ document.getElementById("stats").textContent = "gltf parse error: "+err; });

window.addEventListener("resize", ()=>{
  camera.aspect = view.clientWidth/view.clientHeight;
  camera.updateProjectionMatrix();
  renderer.setSize(view.clientWidth, view.clientHeight);
});
</script></body></html>
"""

if __name__ == "__main__":
    sys.exit(main())
