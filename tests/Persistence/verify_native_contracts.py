"""Read-only native contract audit. Does not load or execute any new mod assembly."""
import hashlib
import json
import pathlib
import os
import subprocess

HERE = pathlib.Path(__file__).resolve().parent
PROJECT = HERE.parent.parent
GAME = pathlib.Path(r"C:\Program Files (x86)\Steam\steamapps\common\Terra Invicta\TerraInvicta_Data\Managed\Assembly-CSharp.dll")
ILSPY = pathlib.Path(os.environ.get("ILSPY_DLL", str(pathlib.Path(__file__).resolve().parents[3] / "90-Shared-Tools/work/engine/ilspycmd/tools/net8.0/any/ilspycmd.dll")))


def decompile(name):
    result = subprocess.run(["dotnet", str(ILSPY), "-t", name, str(GAME)],
                            capture_output=True, text=True, encoding="utf-8", errors="replace", check=True)
    return result.stdout


types = {
    "serializer": decompile("StringSerializationAPI"),
    "manager": decompile("PavonisInteractive.TerraInvicta.GameStateManager"),
    "save": decompile("PavonisInteractive.TerraInvicta.SaveStructure"),
    "bootstrap": decompile("PavonisInteractive.TerraInvicta.Systems.Bootstrap.SolarSystemBootstrap"),
    "control": decompile("GameControl"),
    "data": decompile("FullSerializer.fsData"),
    "reflected": decompile("FullSerializer.Internal.fsReflectedConverter"),
}
checks = []


def check(name, condition):
    checks.append({"name": name, "passed": bool(condition)})
    print(("PASS " if condition else "FAIL ") + name)


serializer = types["serializer"]
manager = types["manager"]
save_method = manager[manager.index("public static bool SaveAllGameStates"):manager.index("public static bool LoadAllGameStates")]
load_method = manager[manager.index("public static bool LoadAllGameStates"):manager.index("public static bool IsValid()")]
bootstrap = types["bootstrap"]
check("Serialize returns fsData", "public static fsData Serialize(Type type, object value)" in serializer)
check("Deserialize takes a type and complete JSON string", "public static object Deserialize(Type type, string serializedState)" in serializer)
check("Root save declares native fields only", "public GameStateID currentID;" in types["save"] and
      "Dictionary<Type, Dictionary<GameStateID, TIGameState>> gamestates" in types["save"])
check("Both native writers serialize SaveStructure", save_method.count("StringSerializationAPI.Serialize(typeof(SaveStructure), value)") == 2)
check("Plain save opens before serializing", save_method.index("new StreamWriter(filepath)") <
      save_method.index("StringSerializationAPI.Serialize"))
check("Compressed save also opens before serializing", save_method.index("File.Create(filepath)") <
      save_method.rindex("StringSerializationAPI.Serialize"))
check("Native save exposes doNotOpenSaveMenu and bool result",
      "SaveAllGameStates(string filepath, bool doNotOpenSaveMenu = false)" in save_method)
check("Load installs gamestates synchronously", "gamestates = saveStructure.gamestates;" in load_method and
      load_method.index("gamestates = saveStructure.gamestates;") < load_method.rindex("return true;"))
check("Compressed and plain readers meet at same Deserialize",
      "new GZipStream(stream, CompressionMode.Decompress)" in types["save"] and
      'StringSerializationAPI.Deserialize(typeof(SaveStructure), text)' in types["save"])
check("Initialize is called after native state initialization passes",
      bootstrap.index("LoadAllGameStates(savefile)") < bootstrap.index("PostGlobalGameStateCreateInit_2()") <
      bootstrap.index("PostInitializationInit_4()") < bootstrap.index("PostAllStartUpInit_5()") <
      bootstrap.index("GameControl.control.Initialize(loadingSave, scenario)"))
check("GameControl.Initialize exposes loadingSave", "public void Initialize(bool loadingSave, IScenario scenario)" in types["control"])
check("fsData exposes dictionary root", "IsDictionary" in types["data"] and "AsDictionary" in types["data"])
reflected = types["reflected"][types["reflected"].index("public override fsResult TryDeserialize"):]
check("Native object converter ignores unknown root properties",
      "i < fsMetaType.Properties.Length" in reflected and
      "data.AsDictionary.TryGetValue(fsMetaProperty2.JsonName" in reflected)

report = {"assembly": str(GAME), "sha256": hashlib.sha256(GAME.read_bytes()).hexdigest(),
          "kind": "native source/API inspection only; no mod execution", "checks": checks}
(HERE / "native-contract-results.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
if not all(item["passed"] for item in checks):
    raise SystemExit(1)
print(f"{len(checks)} native contract checks passed.")
