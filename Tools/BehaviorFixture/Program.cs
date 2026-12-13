using System.Text;
using Barotrauma3D.VisualConstraints;
using Barotrauma;

static ItemBehavior Read(string body) => ItemBehavior.Read(new MemoryStream(Encoding.UTF8.GetBytes(
    "<ItemBehavior schemaVersion=\"1\">" + body + "</ItemBehavior>")));
static void Check(bool value) { if (!value) { throw new Exception("Behavior assertion failed."); } }
var behavior = Read("""
    <Bind source="Vent.SmoothedTotalOxygenFlow" target="part:Rotor" channel="rotation.z" factor=".25"/>
    <Bind source="Gauge.Pressure" target="attachment:Grip" channel="position.x" />
    <Bind source="Wiring.drive" target="clip:use" channel="speed" />
    <On source="Vent.Used" clip="use" />
    <Clip id="use" target="constraint:arm_r" channel="position.z"><Key time="0" value="0"/><Key time="1" value="1"/></Clip>
    """);
ItemBehavior.Register("Gauge.Pressure", c => ((Gauge)c).Pressure);
var vent = new Vent();
var item = new Item(vent);
var other = new Item(new Vent());
void Problem(string message) => throw new Exception(message);
var values = behavior.Evaluate(item,0,Problem);
Check(values["part:Rotor"].Rotation.Z == 2 && values["attachment:Grip"].Position.X == .25f);
Check(!values.ContainsKey("constraint:arm_r"));
vent.OnUsed.Invoke(true);
Check(behavior.Evaluate(item,.1,Problem)["constraint:arm_r"].Position.Z == 0);
Check(Math.Abs(behavior.Evaluate(item,.35,Problem)["constraint:arm_r"].Position.Z - .5f) < .0001f);
Check(!behavior.Evaluate(other,.35,Problem).ContainsKey("constraint:arm_r"));
Check(!behavior.Evaluate(item,1,Problem).ContainsKey("constraint:arm_r"));
try { Read("""<On source="Vent.Used" clip="missing"/>"""); throw new Exception(); } catch (InvalidDataException) { }
Console.WriteLine("Native and custom readers, wire speed, successful use, clip end and instance isolation passed.");

sealed class Vent
{
    public float SmoothedTotalOxygenFlow => 8;
    public readonly NamedEvent<bool> OnUsed = new();
}
sealed class Gauge { public float Pressure => .25f; }
sealed class ConnectionPanel { public readonly List<Connection> Connections = [new()]; }
sealed class Connection
{
    public readonly string Name = "drive";
    public readonly bool IsOutput = false;
    public Sample LastReceivedSignal => new();
}
sealed class Sample { public string value = "2"; }
sealed class Item(Vent vent) { public List<object> Components { get; } = [vent,new Gauge(),new ConnectionPanel()]; }
namespace Barotrauma { public readonly record struct Identifier(string Value); }
