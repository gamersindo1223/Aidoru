"""Windows: python -I tools/check_uma_models.py [Unity Editor/Data directory]. No editor launch."""
from pathlib import Path
import os
import sqlite3
import subprocess
import sys
import tempfile

project = Path(__file__).resolve().parents[1] / 'viewer/CGSSViewer'
src = project / 'Assets/Scripts/App/UmaModels.cs'
version = (project / 'ProjectSettings/ProjectVersion.txt').read_text().splitlines()[0].split()[-1]
data = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path(os.environ['ProgramFiles']) / 'Unity/Hub/Editor' / version / 'Editor/Data'
framework = Path(os.environ['SystemRoot']) / 'Microsoft.NET/Framework64/v4.0.30319'
with tempfile.TemporaryDirectory() as tmp:
    work = Path(tmp)
    root = work / 'test # ウマ'
    (root / 'master').mkdir(parents=True)
    with sqlite3.connect(root / 'master/master.mdb') as db:
        db.executescript('''
            CREATE TABLE chara_data(id,tail_model_id,height,shape,bust,skin,sex,socks);
            INSERT INTO chara_data VALUES(1001,3,1,2,0,2,1,1);
            CREATE TABLE text_data(id,[index],text);
            INSERT INTO text_data VALUES(6,1001,'テスト');
            CREATE TABLE dress_data(id,chara_id,body_type,body_type_sub,head_sub_id,tail_model_id,tail_model_sub_id,body_setting,body_shape,use_gender);
            INSERT INTO dress_data VALUES(1,0,6,1,0,-1,0,2,0,1);
            INSERT INTO dress_data VALUES(34,0,13,0,0,-1,0,4,0,0);
            INSERT INTO text_data VALUES(14,34,'Formal');
            CREATE TABLE chara_dress_color_set(id,dress_id,area_map_id,color_r1,color_r2,color_g1,color_g2,color_b1,color_b2,
                toon_color_r1,toon_color_r2,toon_color_g1,toon_color_g2,toon_color_b1,toon_color_b2);
            INSERT INTO chara_dress_color_set(id,dress_id,area_map_id) VALUES(11,34,0),(12,34,0),(13,34,1),(14,35,0);
            CREATE TABLE chara_dress_color_set_default(chara_id,color_set_id);
            INSERT INTO chara_dress_color_set_default VALUES(1001,12);
        ''')
    db.close()
    with sqlite3.connect(root / 'meta') as db:
        db.execute('CREATE TABLE a(n TEXT,h TEXT,d TEXT,e INTEGER)')
        for i, stem in enumerate(('bdy1001_01','bdy1001_02','chr1001_00','tail0003_00','bdy0006_01','bdy1001_03')):
            folder = {'bdy': 'body', 'chr': 'head', 'tai': 'tail'}[stem[:3]]
            name = f'3d/chara/{folder}/{stem}/pfb_{stem}' + ('_01_1_2_0' if i == 4 else '')
            key = f'AB{i}'
            db.execute('INSERT INTO a VALUES (?,?,?,?)', (name, key, '', int(i == 1)))
            (root / 'dat/AB').mkdir(parents=True, exist_ok=True)
            (root / 'dat/AB' / key).write_bytes(b'UnityFS\0' if i != 5 else b'invalid')
        db.execute('INSERT INTO a VALUES (?,?,?,?)', ('3d/chara/body/bdy0013_00/pfb_bdy0013_00_00_1_2_0', 'AB0', '', 0))
        db.execute('INSERT INTO a VALUES (?,?,?,?)', ('3d/chara/body/bdy0013_00/textures/tex_bdy0013_00_00_0_0_00_area', 'AB0', '', 0))
        db.execute('INSERT INTO a VALUES (?,?,?,?)', ('chara/chr1001/chr_icon_1001', 'AB7', '', 0))
        for stem, diffuse, mask in [('body/bdy0006_01','00_2_0_00','00_0_0_00'), ('body/bdy0013_00','00_2_0','00_0_0'), ('tail/tail0003_00','1001','0000')]:
            for suffix in ('diff','shad_c','base','ctrl'):
                variant = diffuse if suffix in ('diff','shad_c') else mask
                name = f'3d/chara/{stem}/textures/tex_{stem.split("/")[1]}_{variant}_{suffix}'
                db.execute('INSERT INTO a VALUES (?,?,?,?)', (name, 'AB0', '', 0))
        db.execute('INSERT INTO a VALUES (?,?,?,?)', ('3d/chara/body/bdy1001_04/pfb_bdy1001_04','AB0','missing',0))
        db.execute('INSERT INTO a VALUES (?,?,?,?)', ('3d/chara/body/bdy1001_05/pfb_bdy1001_05','AB0','cycle',0))
        db.execute('INSERT INTO a VALUES (?,?,?,?)', ('cycle','AB0','cycle',0))
    db.close()
    (work / 'Check.cs').write_text('''
using System;
using System.Linq;
using System.Reflection;
using System.Collections;
using CGSSViewer.App;
class Check {
    static void Main(string[] args) {
        if (!new[] { "pfb_mbdy1001_01", "3d/chara/mini/head/mchr1001_00", "live_dresspetit_01", "Alice (CHIBI)", "miniChara_42" }.All(ModelVariant.IsChibi) ||
            new[] { "pfb_bdy1001_01", "3d_chara_head_0229_2059_hq.unity3d", "Minion", "Dominique", "body_sd" }.Any(ModelVariant.IsChibi))
            throw new Exception("Chibi filter");
        var labels = UmaModels.List(args[0]).ToArray();
        if (!labels.SequenceEqual(new[] {"1001_0006_01_01  テスト", "1001_0013_00_00  テスト", "1001_01  テスト"})) throw new Exception(string.Join(",", labels));
        var entries = UmaModels.Catalog(args[0]);
        var formal = entries.Single(e => e.DressId == "34");
        if (entries[0].IsGeneric || formal.DressName != "Formal" || formal.HasPortrait || formal.DefaultColorSetId != "12" ||
            !formal.ColorSetIds.SequenceEqual(new[] {"11", "12"})) throw new Exception("Wrong outfit, palette or portrait");
        System.IO.File.Copy(System.IO.Path.Combine(args[0], "dat/AB/AB0"), System.IO.Path.Combine(args[0], "dat/AB/AB7"));
        if (!UmaModels.Catalog(args[0], refresh: true).All(e => e.HasPortrait)) throw new Exception("Stale catalog after rescan");
        var choices = (IDictionary)typeof(UmaModels).GetField("choices", BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
        var m = choices[labels[0]];
        var maps = (string[])m.GetType().GetField("BodyMaps").GetValue(m);
        if (!maps[0].EndsWith("tex_bdy0006_01_00_2_0_00")) throw new Exception("Incorrect skin or colour");
        if (!m.GetType().GetField("Tail").GetValue(m).ToString().EndsWith("pfb_tail0003_00")) throw new Exception("Incorrect tail");
        Console.WriteLine("UmaModels catalog OK");
    }
}''', encoding='utf-8-sig')
    refs = [framework / f'{lib}.dll' for lib in ('mscorlib', 'System', 'System.Core', 'netstandard')]
    refs += [data / f'Managed/UnityEngine/UnityEngine.{lib}Module.dll' for lib in ('Core','AssetBundle','Animation')]
    subprocess.run([data / 'NetCoreRuntime/dotnet.exe', data / 'DotNetSdkRoslyn/csc.dll', '-nologo', '-nostdlib', '-langversion:9',
                    *[f'-r:{p}' for p in refs], '-out:Check.exe', src, src.with_name('ModelVariant.cs'), 'Check.cs'], cwd=work, check=True)
    (work / 'Check.exe.config').write_text('<configuration><runtime><assemblyBinding xmlns="urn:schemas-microsoft-com:asm.v1">' + ''.join(
        f'<dependentAssembly><assemblyIdentity name="{dll.stem}"/><codeBase version="0.0.0.0" href="{dll.as_uri()}"/></dependentAssembly>'
        for dll in refs[-3:]) + '</assemblyBinding></runtime></configuration>')
    subprocess.run([work / 'Check.exe', root], cwd=work, check=True, timeout=15)
