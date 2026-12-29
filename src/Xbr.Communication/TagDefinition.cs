using System.Globalization;
using System.Xml.Linq;
namespace Xbr.Communication;

public sealed record TagDefinition(string Name, string Address, string DataTypeCode, int Length = -1,
    string StringEncoding = "ASCII", string Expression = "", string Unit = "", string Description = "", string DefaultValue = "")
{
    public static readonly string[] DataTypes = ["bool", "byte", "short", "ushort", "int", "uint", "long", "ulong", "float", "double", "string"];
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Address) || !DataTypes.Contains(DataTypeCode) || Length > 65535)
            throw new ArgumentException($"点位 {Name}: 地址、类型或长度无效。");
    }
    public XElement ToXml(XElement? original = null)
    {
        var e = original == null ? new XElement("DataTableItem") : new XElement(original);
        foreach (var (key, value) in new[]{("Name",Name),("Address",Address),("DataTypeCode",DataTypeCode),("Length",Length==-1?null:Length.ToString(CultureInfo.InvariantCulture)),
            ("StringEncoding",DataTypeCode=="string"?StringEncoding:null),("Expression",string.IsNullOrEmpty(Expression)?null:Expression),
            ("Unit",string.IsNullOrEmpty(Unit)?null:Unit),("Description",string.IsNullOrEmpty(Description)?null:Description),
            ("DefaultValue",string.IsNullOrEmpty(DefaultValue)?null:DefaultValue)}) e.SetAttributeValue(key, value);
        return e;
    }
    public static TagDefinition FromXml(XElement e)
    {
        string Get(string name, string fallback = "") => e.Attribute(name)?.Value ?? fallback;
        int len = int.TryParse(Get("Length"), out var length) ? length : -1;
        var result = new TagDefinition(Get("Name"), Get("Address"), Get("DataTypeCode").ToLowerInvariant(), len, Get("StringEncoding", "ASCII"), Get("Expression"), Get("Unit"), Get("Description"),Get("DefaultValue")); result.Validate(); return result;
    }
}
public sealed record TagSample(TagDefinition Tag, DateTimeOffset Timestamp, string Value, double? NumericValue, int ErrorCode = 0, string Error = "")
{
    public bool Success => string.IsNullOrEmpty(Error);
}
public sealed record TableDefinition(IReadOnlyList<TagDefinition> Tags, int Interval = 1000, int SleepTime = 0)
{
    public static TableDefinition Load(XElement e)
    {
        int Read(string key, int fallback) => int.TryParse(e.Attribute(key)?.Value, out var n) ? n : fallback;
        var table = new TableDefinition(e.Elements("DataTableItem").Select(TagDefinition.FromXml).ToArray(), Read("Interval", 1000), Read("SleepTime", 0));
        if (table.Interval < 0 || table.SleepTime < 0 || table.Tags.Count > 200) throw new ArgumentException("点表最多200项，间隔不能为负数。");
        return table;
    }
    public XElement Save(XElement? source = null)
    {
        var e = source == null ? new XElement("DataTable") : new XElement(source);
        var old = e.Elements("DataTableItem").ToArray(); e.Elements("DataTableItem").Remove();
        e.SetAttributeValue("Interval", Interval); e.SetAttributeValue("SleepTime", SleepTime);
        var remaining = old.ToList();
        foreach (var tag in Tags)
        {
            var match = remaining.FirstOrDefault(x => (string?)x.Attribute("Address") == tag.Address && (string?)x.Attribute("Name") == tag.Name && string.Equals((string?)x.Attribute("DataTypeCode"), tag.DataTypeCode, StringComparison.OrdinalIgnoreCase));
            if (match != null) remaining.Remove(match);
            e.Add(tag.ToXml(match));
        }
        return e;
    }
}

// Explicit bounded retention, including failed samples. Failure is never replaced by zero.
public sealed record TrendFrame(DateTimeOffset Timestamp, IReadOnlyDictionary<string, double?> Values);
public sealed record BatchParseDefinition(string Name, string Type, string Length, int ByteIndex);
public sealed record BatchParseResult(string Name, string Type, string Value, string Code, string Error = "")
{
    public bool Success => string.IsNullOrEmpty(Error);
}

public sealed record TrendPlot(DateTime[] Times, double[][] Columns, int RetainedRounds, int ValidPoints,int Failures);

public sealed class TrendBuffer(int capacity = 4000)
{
    // One scan has one timestamp. Index it as it arrives rather than rebuilding
    // and sorting all of the per-tag dictionaries on every chart refresh.
    private sealed class Round(DateTimeOffset time)
    {
        public DateTimeOffset Time { get; }=time;
        public Dictionary<string,(int Count,double? Value)> Cells {get;}=new();
    }

    private readonly Dictionary<string, Queue<TagSample>> samples = new();
    private readonly SortedDictionary<DateTimeOffset,Round> timeline = new();
    private readonly Dictionary<string,(int Valid,int Failed)> totals=new();
    public int Capacity { get; } = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    public void Add(string id,TagSample sample)
    {
        if(!samples.TryGetValue(id,out var queue))samples[id]=queue=new();
        queue.Enqueue(sample);
        if(!timeline.TryGetValue(sample.Timestamp,out var row))timeline.Add(sample.Timestamp,row=new(sample.Timestamp));
        var cell=row.Cells.GetValueOrDefault(id);
        row.Cells[id]=(cell.Count+1,sample.Success?sample.NumericValue:null);
        var count=totals.GetValueOrDefault(id);
        if (!sample.Success)count.Failed++;
        else if(sample.NumericValue.HasValue)count.Valid++;
        if(queue.Count>Capacity)
        {
            var old=queue.Dequeue();
            var discarded=timeline[old.Timestamp];
            var prior=discarded.Cells[id];
            // Multiple samples can have the same system-clock timestamp.
            // Keep the latest reading until its last duplicate is evicted.
            if(prior.Count>1)discarded.Cells[id]=(prior.Count-1,prior.Value);
            else discarded.Cells.Remove(id);
            if(discarded.Cells.Count==0)timeline.Remove(old.Timestamp);
            if(!old.Success)count.Failed--;
            else if(old.NumericValue.HasValue)count.Valid--;
        }
        totals[id]=count;
    }

    public TrendPlot Project(IEnumerable<string> ids,TimeSpan? window=null)
    {
        var selected=ids.Distinct().ToArray();
        if(selected.Length==0)return new([],[],0,0,0);
        int retained=0,valid=0,errors=0;
        foreach(var id in selected)
        {
            var totalsForTag=totals.GetValueOrDefault(id);
            valid+=totalsForTag.Valid;
            errors+=totalsForTag.Failed;
        }

        List<Round> complete=new(Math.Min(Capacity,timeline.Count));
        foreach (var round in timeline.Values)
        {
            bool any=false,all=true;
            foreach (string id in selected)
            {
                bool found=round.Cells.TryGetValue(id,out var cell);
                any|=found;
                all&=found && cell.Value.HasValue;
                if(any && !all)break;
            }
            if(any)retained++;
            if(all)complete.Add(round);
        }
        int first=0;
        if(window.HasValue && complete.Count>0)
        {
            var cutoff=complete[^1].Time-window.Value;
            while(first<complete.Count && complete[first].Time<cutoff)first++;
        }
        int length=complete.Count-first;
        var times=new DateTime[length];
        var values=new double[selected.Length][];
        for(int col=0;col<selected.Length;col++)values[col]=new double[length];
        for(int n=0;n<length;n++)
        {
            var round=complete[first+n];
            times[n]=round.Time.LocalDateTime;
            for(int col=0;col<selected.Length;col++)
                values[col][n]=round.Cells[selected[col]].Value!.Value;
        }
        return new(times,values,retained,valid,errors);
    }
    public IReadOnlyList<TagSample> Get(string id) => samples.TryGetValue(id, out var q) ? q.ToArray() : [];
    public IReadOnlyList<TrendFrame> GetFrames(IEnumerable<string> ids)
    {
        var selected = ids.Distinct().ToArray();
        var rows = new Dictionary<DateTimeOffset, Dictionary<string, double?>>();
        foreach (var id in selected)
        {
            if (!samples.TryGetValue(id, out var series)) continue;
            foreach (var sample in series)
            {
                if (!rows.TryGetValue(sample.Timestamp, out var row))
                    rows[sample.Timestamp] = row = selected.ToDictionary(key => key, _ => (double?)null);
                row[id] = sample.Success ? sample.NumericValue : null;
            }
        }
        return rows.OrderBy(pair => pair.Key).Select(pair => new TrendFrame(pair.Key, pair.Value)).ToArray();
    }
    public IReadOnlyList<TrendFrame> GetCompleteFrames(IEnumerable<string> ids, TimeSpan? window = null)
    {
        var selected = ids.Distinct().ToArray();
        var frames = GetFrames(selected).Where(frame => selected.All(id => frame.Values[id].HasValue)).ToArray();
        if (!window.HasValue || frames.Length == 0) return frames;
        var cutoff = frames[^1].Timestamp - window.Value;
        return frames.Where(frame => frame.Timestamp >= cutoff).ToArray();
    }
    public void Remove(string id)
    {
        if (!samples.Remove(id, out var queue)) return;
        totals.Remove(id);
        foreach (var sample in queue)
        {
            // A timestamp can be shared by readings from several channels.
            if (!timeline.TryGetValue(sample.Timestamp, out var round)) continue;
            round.Cells.Remove(id);
            if (round.Cells.Count == 0) timeline.Remove(sample.Timestamp);
        }
    }

    public void Clear() { samples.Clear(); timeline.Clear(); totals.Clear(); }
    public string ToCsv()
    {
        static string Quote(string value) => PointImport.QuoteCell(value);
        var lines = new List<string> { "Timestamp,Name,Address,Type,Value,Unit,ErrorCode,Error" };
        foreach (var s in samples.Values.SelectMany(q => q).OrderBy(s => s.Timestamp)) lines.Add(string.Join(",", new[] { s.Timestamp.ToString("O"), s.Tag.Name, s.Tag.Address, s.Tag.DataTypeCode, s.Value, s.Tag.Unit, s.ErrorCode.ToString(CultureInfo.InvariantCulture), s.Error }.Select(Quote)));
        return string.Join(Environment.NewLine, lines);
    }
}
