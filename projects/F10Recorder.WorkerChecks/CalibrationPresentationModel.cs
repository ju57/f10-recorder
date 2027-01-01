#nullable enable
using System.Diagnostics;
using System.Text.Json;

namespace F10Recorder;

record PresentationRow(long Ordinal,int Id,long Present,long Before,long After,uint Accumulated,bool Coalesced,bool Protected,bool Released);
record PresentationBirth(int Id,long Present,long EarliestPresent)
{
    internal (double Minimum,double Maximum) ResidualBounds(double actual,double epoch,double frequency)
        =>(actual-(Present-epoch)/frequency,actual-(EarliestPresent-epoch)/frequency);
}

// Future production caller must feed only rows created while owning the SAME
// DXGI frame-info/texture and release it before committing the row. Pure here.
sealed class PresentationTimeline
{
    readonly Dictionary<int,PresentationBirth> _births=[];
    readonly Dictionary<int,PresentationBirth> _nextBirths=[];
    readonly long _frequency;
    readonly bool _allowAdjacentTransition;
    long _ordinal,_present,_lastAfter;
    int? _id;
    int _transitions;
    bool _failed,_complete;
    public bool Ready=>!_failed&&_transitions>=2;
    public long LastQualifiedRow {get;private set;}
    public bool HasSuccessor(int marker)=>_nextBirths.ContainsKey(marker);
    public int SuccessorId(int marker)=>_nextBirths[marker].Id;
    public PresentationBirth Birth(int value)=>_births[value];
    public PresentationTimeline(long frequency,bool allowAdjacentTransition=false)
    {
        if(frequency<=0)
        {
            throw new IOException("Positive native QPC frequency required");
        }
        this._frequency=frequency;
        this._allowAdjacentTransition=allowAdjacentTransition;
    }
    void Require(bool condition,string error)
    { if(!condition){_failed=true;throw new IOException(error);} }
    public void Add(PresentationRow row,bool qualifyPictures=true)
    {
        Require(!_failed&&!_complete,"Sticky failure/closed timeline");
        // v4 proves the fixture marker ROI from the acquired texture. The global
        // protected-content mask flag remains diagnostic; it proves no full-frame clearance.
        Require(row.Ordinal==_ordinal+1&&row.Before>0&&row.Before>=_lastAfter&&row.Before<=row.After&&row.Released,"Frame ownership/ordinal/clock failure");
        _ordinal=row.Ordinal;_lastAfter=row.After;
        if(qualifyPictures)
        {
            LastQualifiedRow=_ordinal;
        }
        if(row.Present==0&&row.Accumulated==0)
        {
            return; // Explicit pointer-only event; not an image presentation.
        }
        Require(row.Present>_present&&row.Present<=row.After&&row.Accumulated>0&&row.Id is >=0 and <0x1000000,"Invalid native presentation row");
        bool bootstrap=_id==null;
        Require(bootstrap||row.Id>=_id,"Reused/backward visual ID");
        if(!qualifyPictures)
        {
            Require(Ready,"Cannot skip presentation bootstrap");
            _id=row.Id;_present=row.Present;return;
        }
        if(!Ready&&row.Accumulated>1)
        {
            // Raw rows and ownership/ordinal/native-clock checks remain intact.
            // No birth in this unproved prefix can qualify a captured picture.
            _births.Clear();_nextBirths.Clear();_transitions=0;
            _id=row.Id;_present=row.Present;return;
        }
        // The pinned forward-only/no-wrap fixture cannot hide another marker
        // between adjacent IDs. The two observed presents bound the new birth.
        bool boundedTransition=_allowAdjacentTransition&&Ready&&row.Accumulated==2&&_id.HasValue&&row.Id==_id.Value+1;
        Require(bootstrap||row.Accumulated==1||row.Id==_id||boundedTransition,"Unobserved/coalesced marker transition cannot qualify");
        if(!bootstrap&&row.Id!=_id)
        {
            var birth=new PresentationBirth(row.Id,row.Present,boundedTransition?_present:row.Present);
            if(_births.ContainsKey(_id!.Value))
            {
                _nextBirths.Add(_id.Value,birth);
            }
            _births.Add(row.Id,birth);_transitions++;
        }
        // Bootstrap ID has no proved birth and is deliberately NOT recorded.
        _id=row.Id;_present=row.Present;
    }
    public void Complete(bool observerJoined,bool nativeOwnersClosed,bool traceComplete)
    { Require(!_complete&&!_failed&&Ready&&observerJoined&&nativeOwnersClosed&&traceComplete,"Incomplete presentation closure");_complete=true; }
    public void CheckFrame(int sourceId,double sourceQpc,double bridgeSeconds)
    {
        Require(_complete&&!_failed&&double.IsFinite(sourceQpc)&&sourceQpc>=0&&double.IsFinite(bridgeSeconds)&&bridgeSeconds>=0&&bridgeSeconds<=.002,"Closed finite independent presentation trace/original bridge bound required");
        bool haveCurrent=_births.TryGetValue(sourceId,out var current),haveNext=_nextBirths.TryGetValue(sourceId,out var next);
        Require(haveCurrent&&haveNext,"Current and next independently observed presentation required");
        double tolerance=_frequency*(1d/60+bridgeSeconds);
        Require(double.IsFinite(tolerance),"Finite original one-frame+bridge tolerance required");
        // Use the most restrictive edge of each birth interval so the original
        // tolerance holds for every possible presentation time in the interval.
        Require(sourceQpc>=current!.Present-tolerance&&sourceQpc<=next!.EarliestPresent+tolerance,"Source picture outside unchanged one-frame+bridge presentation bounds");
    }
}

static class BarcodeRaster
{
    public static int Decode(byte[] bgra,int pitch)
    {
        if(pitch<576*4||pitch>8192||bgra.Length!=pitch*48)
        {
            throw new IOException("Bounded BGRA8 ROI required");
        }
        int id=0;
        for(int bit=0;bit<24;bit++)
        {
            int Cell(int row)
            {
                long sum=0;
                for(int y=row*24;y<(row+1)*24;y++)
                {
                    for(int x=bit*24;x<(bit+1)*24;x++)
                {int p=y*pitch+x*4;sum+=bgra[p]+bgra[p+1]+bgra[p+2];}
                }
                return (int)(sum/(24*24*3));
            }
            int a=Cell(0),b=Cell(1);
            if(!(a<=70||a>=180)||!(b<=70||b>=180)||(a>=180)==(b>=180))
            {
                throw new IOException("Ambiguous native barcode/complement");
            }
            if(a>=180)
            {
                id|=1<<bit;
            }
        }
        return id;
    }
}

