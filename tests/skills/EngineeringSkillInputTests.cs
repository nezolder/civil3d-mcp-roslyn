using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// Only validation/statistics prefixes execute. Native Civil members are not referenced by this assembly.
internal static class EngineeringSkillInputTests
{
    private sealed record Probe(string Name, string File, bool Expected,
        Dictionary<string, string> Values, string? Tail = null, Action<object>? Check = null);

    internal static void Run(string root, IEnumerable<MetadataReference> references)
    {
        var probes = new List<Probe>();
        var fromPolyline = "alignments/create_alignment_from_polyline.skill.md";
        var polyline = new Dictionary<string, string> {
            ["sourceHandle"] = "\"F0A\"", ["alignmentName"] = "\"軸\"",
            ["alignmentStyleName"] = "\"Väg · I\"", ["alignmentLabelSetName"] = "\"Légende\""
        };
        Add(fromPolyline, "explicit alignment style and label set", true, polyline);
        Add(fromPolyline, "missing alignment style", false, Change(polyline, "alignmentStyleName", "\"\""));
        Add(fromPolyline, "blank alignment label set", false, Change(polyline, "alignmentLabelSetName", "\" \""));

        var pvis = "profiles/create_design_profile_from_pvis.skill.md";
        var profile = new Dictionary<string, string> {
            ["alignmentHandle"] = "\"AB12\"", ["profileName"] = "\"Design-01\"",
            ["profileStyleName"] = "\"Design style\"", ["profileLabelSetName"] = "\"Design labels\"",
            ["pviData"] = "new (double station, double elevation, double curveLength)[] { (0,100,0), (100,102,40), (200,101,0) }"
        };
        Add(pvis, "unconfigured profile refuses authoring", false, new());
        Add(pvis, "symmetric curve input reaches host boundary", true, profile);
        Add(pvis, "two-point straight grade accepted", true, Change(profile, "pviData", "new (double station, double elevation, double curveLength)[] {(10,100,0),(20,101,0)}"));
        Add(pvis, "descending stations refused", false, Change(profile, "pviData", "new (double station, double elevation, double curveLength)[] {(20,100,0),(10,101,0)}"));
        Add(pvis, "duplicate stations refused", false, Change(profile, "pviData", "new (double station, double elevation, double curveLength)[] {(10,100,0),(10,101,0)}"));
        Add(pvis, "nonfinite elevations refused", false, Change(profile, "pviData", "new (double station, double elevation, double curveLength)[] {(0,100,0),(100,double.NaN,0)}"));
        Add(pvis, "endpoint curve refused", false, Change(profile, "pviData", "new (double station, double elevation, double curveLength)[] {(0,100,10),(100,101,0)}"));
        Add(pvis, "overlapping curves refused", false, Change(profile, "pviData", "new (double station, double elevation, double curveLength)[] {(0,100,0),(100,102,150),(200,100,150),(300,102,0)}"));
        Add(pvis, "collinear curved PVI refused", false, Change(profile, "pviData", "new (double station, double elevation, double curveLength)[] {(0,100,0),(100,101,40),(200,102,0)}"));
        Add(pvis, "unconfigured style refused", false, Change(profile, "profileStyleName", "\"PROFILE_STYLE_NAME\""));
        Add(pvis, "over-limit PVI list refused", false, Change(profile, "pviData", "Enumerable.Range(0,201).Select(i=>(station:(double)i,elevation:100.0,curveLength:0.0)).ToArray()"));

        var sections = "sections/create_section_views.skill.md";
        var section = new Dictionary<string, string> {
            ["groupHandle"]="\"AB12\"", ["startStation"]="0.0", ["endStation"]="100.0",
            ["viewNamePrefix"]="\"Cross section\"", ["styleName"]="\"Road section\"", ["bandSetStyleName"]="\"Road bands\""
        };
        Add(sections,"unconfigured views refuse authoring",false,new());
        Add(sections,"configured section selection accepted",true,section);
        Add(sections,"single-station selection accepted",true,Change(section,"endStation","0.0"));
        Add(sections,"reversed range refused",false,Change(section,"endStation","-1.0"));
        Add(sections,"nonfinite placement refused",false,Change(section,"originX","double.PositiveInfinity"));
        Add(sections,"negative clearance refused",false,Change(section,"gapY","-1.0"));
        Add(sections,"over-limit view batch refused",false,Change(section,"viewLimit","51"));
        Add(sections,"zero columns refused",false,Change(section,"columns","0"));
        Add(sections,"placeholder band style refused",false,Change(section,"bandSetStyleName","\"SECTION_VIEW_BAND_SET_STYLE_NAME\""));

        var comparison="surfaces/compare_surface_elevations.skill.md";
        var surface = new Dictionary<string,string> {
            ["surfaceAHandle"]="\"AB12\"", ["surfaceBHandle"]="\"CD34\"",
            ["samplePoints"]="new (double x,double y)[] {(0,0),(1,1)}", ["tolerance"]="1.0"
        };
        Add(comparison,"unconfigured comparison refused",false,new());
        Add(comparison,"configured comparison accepted",true,surface);
        Add(comparison,"same surface handle refused",false,Change(surface,"surfaceBHandle","\"ab12\""));
        Add(comparison,"duplicate XY samples refused",false,Change(surface,"samplePoints","new (double x,double y)[] {(0,0),(0,0)}"));
        Add(comparison,"nonfinite XY refused",false,Change(surface,"samplePoints","new (double x,double y)[] {(0,double.NaN)}"));
        Add(comparison,"negative tolerance refused",false,Change(surface,"tolerance","-0.1"));
        Add(comparison,"over-limit point set refused",false,Change(surface,"samplePoints","Enumerable.Range(0,2001).Select(i=>(x:(double)i,y:0.0)).ToArray()"));
        Add(comparison,"over-limit details refused",false,Change(surface,"detailLimit","201"));
        Add(comparison,"zero tolerance accepted",true,Change(surface,"tolerance","0.0"));
        probes.Add(new("signed statistics match hand-calculated values",comparison,true,surface,
            "return new { success=true, statistics=summarize(new double[] {-1,0,1,2}) };", result=> {
                var s=Property(result,"statistics")!;
                Near(s,"mean",0.5); Near(s,"rmse",Math.Sqrt(1.5)); Near(s,"mae",1);
                Near(s,"standardDeviation",Math.Sqrt(1.25)); Near(s,"median",0.5); Near(s,"p95Absolute",1.85);
                Equal(s,"withinTolerance",3); Equal(s,"outsideTolerance",1);
            }));
        probes.Add(new("missing coverage cannot masquerade as zero error",comparison,true,surface,
            "return new { success=true, statistics=summarize(Array.Empty<double>()) };", result=> {
                if(Property(result,"statistics") is not null) throw new InvalidOperationException("Empty differences require null statistics.");
            }));
        probes.Add(new("identical sampled elevations produce zero statistics",comparison,true,surface,
            "return new { success=true, statistics=summarize(new double[] {0,0,0}) };", result=> {
                var s=Property(result,"statistics")!; Near(s,"rmse",0); Near(s,"standardDeviation",0); Equal(s,"withinTolerance",3);
            }));
        probes.Add(new("large finite differences avoid square overflow",comparison,true,surface,
            "return new { success=true, statistics=summarize(new double[] {1e200,1e200}) };", result=> {
                var s=Property(result,"statistics")!; Near(s,"rmse",1e200,1e-12); Near(s,"mean",1e200,1e-12); Near(s,"standardDeviation",0);
            }));

        var quantities="sections/material_quantity_report.skill.md";
        var quantity=new Dictionary<string,string> {
            ["groupHandle"]="\"AB12\"", ["materialListGuid"]="\"11111111-1111-1111-1111-111111111111\"",
            ["startStation"]="0.0",["endStation"]="100.0"
        };
        Add(quantities,"unconfigured quantity selection refused",false,new());
        Add(quantities,"configured quantity selection accepted",true,quantity);
        Add(quantities,"empty GUID refused",false,Change(quantity,"materialListGuid","\"00000000-0000-0000-0000-000000000000\""));
        Add(quantities,"malformed GUID refused",false,Change(quantity,"materialListGuid","\"first list\""));
        Add(quantities,"zero quantity row limit refused",false,Change(quantity,"limit","0"));
        Add(quantities,"over-limit quantity report refused",false,Change(quantity,"limit","1001"));
        Add(quantities,"reversed quantity range refused",false,Change(quantity,"startStation","101.0"));
        Add(quantities,"negative quantity page refused",false,Change(quantity,"rowOffset","-1"));
        Add(quantities,"missing scan budget refused",false,Change(quantity,"scanLimit","0"));
        Add(quantities,"unknown quantity view refused",false,Change(quantity,"view","\"csv\""));
        Add(quantities,"archive offset refused",false,Change(Change(quantity,"view","\"archive\""),"rowOffset","2"));

        var target="corridors/corridor_target_audit.skill.md";
        var targetValues=new Dictionary<string,string>{["corridorHandle"]="\"AB12\""};
        Add(target,"placeholder corridor refused",false,new());
        Add(target,"configured corridor audit accepted",true,targetValues);
        Add(target,"zero corridor handle refused",false,Change(targetValues,"corridorHandle","\"0\""));
        Add(target,"signed-overflow corridor handle refused",false,Change(targetValues,"corridorHandle","\"FFFFFFFFFFFFFFFF\""));
        Add(target,"zero target limit refused",false,Change(targetValues,"targetLimit","0"));
        Add(target,"over-limit mapped objects refused",false,Change(targetValues,"targetObjectLimit","26"));
        Add(target,"negative mapping offset refused",false,Change(targetValues,"targetOffset","-1"));
        Add(target,"negative object offset refused",false,Change(targetValues,"targetObjectOffset","-1"));
        Add(target,"malformed baseline guid refused",false,Change(targetValues,"baselineGuid","\"Main\""));
        Add(target,"empty region guid refused",false,Change(targetValues,"regionGuid","\"00000000-0000-0000-0000-000000000000\""));

        var dref="references/data_reference_audit.skill.md";
        Add(dref,"default bounded reference audit accepted",true,new());
        Add(dref,"zero reference detail limit refused",false,new(){["limit"]="0"});
        Add(dref,"over-limit reference details refused",false,new(){["limit"]="101"});
        Add(dref,"single reference category accepted",true,new(){["categoryFilter"]="\"surfaces\""});
        Add(dref,"unknown reference category refused",false,new(){["categoryFilter"]="\"everything\""});
        Add(dref,"null reference category refused",false,new(){["categoryFilter"]="null"});
        Add(dref,"zero reference scan limit refused",false,new(){["scanLimit"]="0"});
        Add(dref,"over-limit reference scan refused",false,new(){["scanLimit"]="10001"});

        var rowsFile="sections/survey_row_station_candidates.skill.md";
        var rowValues=new Dictionary<string,string>{["alignmentHandle"]="\"AB12\""};
        Add(rowsFile,"placeholder alignment refused",false,new());
        Add(rowsFile,"configured row search accepted",true,rowValues);
        Add(rowsFile,"zero max offset refused",false,Change(rowValues,"maxOffset","0.0"));
        Add(rowsFile,"tiny row gap refused",false,Change(rowValues,"rowGap","0.01"));
        Add(rowsFile,"rounding above row gap refused",false,Change(rowValues,"roundTo","2.0"));
        Add(rowsFile,"zero minimum points refused",false,Change(rowValues,"minPoints","0"));
        Add(rowsFile,"reversed row range refused",false,Change(Change(rowValues,"rangeStart","100.0"),"rangeEnd","50.0"));
        Add(rowsFile,"over-limit row details refused",false,Change(rowValues,"detailLimit","1001"));
        Add(rowsFile,"over-limit point scan refused",false,Change(rowValues,"scanLimit","1000001"));
        Add(rowsFile,"too many point groups refused",false,Change(rowValues,"pointGroupNames",
            "string.Join(\"|\",Enumerable.Range(0,51).Select(i=>\"G\"+i))"));
        // Straight row at 10, a row skewed by slope 0.2 crossing at 30, and one stray point at 20.
        const string rowPoints="var pts=new (double station,double offset,int index)[] {(10.0,-5,0),(10.1,0,1),(9.9,5,2),"
            +"(28.8,-6,3),(29.4,-3,4),(30.0,0,5),(30.6,3,6),(31.2,6,7),(20.0,2,8)};";
        probes.Add(new("rows split at station gaps with skew fit",rowsFile,true,rowValues,
            rowPoints+"var rows=GroupRows(pts); var a=EvaluateRow(rows[0]); var b=EvaluateRow(rows[2]); var c=EvaluateRow(rows[1]);"
            +"return new { success=rows.Count==3 && a.rejection==null && b.rejection==null && c.rejection==\"too few points\" && rows[1].Count==1,"
            +"aStation=a.station, aRms=a.rms, bStation=b.station, bCrossing=b.crossing.Value, bSkew=b.skewDeg, bRms=b.rms, bLeft=b.left, bRight=b.right };",
            result=> {
                Near(result,"aStation",10.0,1e-9); Near(result,"bStation",30.0,1e-9); Near(result,"bCrossing",30.0,1e-9);
                Near(result,"bSkew",Math.Atan(0.2)*180/Math.PI,1e-9); Near(result,"bRms",0,1e-9);
                Equal(result,"bLeft",2); Equal(result,"bRight",2);
            }));
        probes.Add(new("one-sided rows and narrow rows rejected by option",rowsFile,true,Change(rowValues,"requireCrossing","true"),
            "var one=new List<(double station,double offset,int index)>{(50,1,0),(50.2,4,1),(50.1,8,2)};"
            +"var narrow=new List<(double station,double offset,int index)>{(60,-0.5,0),(60,0,1),(60,0.5,2)};"
            +"return new { success=EvaluateRow(one).rejection==\"points on one side only\" && EvaluateRow(narrow).rejection==\"offset span below minOffsetSpan\" };"));
        probes.Add(new("line measured along the road rejected for spread",rowsFile,true,rowValues,
            "var kerb=Enumerable.Range(0,41).Select(i=>(station:i*0.5,offset:5.0+i%2,index:i)).ToList();"
            +"var rows=GroupRows(kerb);"
            +"return new { success=rows.Count==1 && EvaluateRow(rows[0]).rejection==\"station spread above maxRowSpread\" };"));
        probes.Add(new("one-offset row falls back to the median station",rowsFile,true,Change(rowValues,"minOffsetSpan","0.0"),
            "var row=new List<(double station,double offset,int index)>{(70.0,3,0),(70.4,3,1),(70.2,3,2),(70.3,3,3)};"
            +"var r=EvaluateRow(row); return new { success=r.rejection==null && !r.crossing.HasValue, station=r.station };",
            result=>Near(result,"station",70.25,1e-9)));
        probes.Add(new("layer and block wildcards include and exclude",rowsFile,true,
            Change(Change(Change(rowValues,"layerFilter","\" GEO_* | pont? \""),"excludeLayers","\"GEO_FA*\""),"excludeBlockNames","\"FA*|ESZAK\""),
            "return new { success=layerMatches(\"geo_szegely\") && layerMatches(\" PONT1 \") && layerMatches(\"FELMERES|GEO_TENGELY\")"
            +" && !layerMatches(\"PONT\") && !layerMatches(\"GEO_FA2\") && !layerMatches(\"FELMERES|GEO_FA\") && !layerMatches(\"0\") && !layerMatches(null)"
            +" && blockMatches(\"PONTJEL\") && !blockMatches(\"FA_LOMB\") && !blockMatches(\"xref|eszak\") && blockMatches(null) };"));
        probes.Add(new("empty filters keep every name",rowsFile,true,rowValues,
            "return new { success=layerMatches(\"anything\") && layerMatches(null) && blockMatches(\"\") && blockMatches(\"X|Y\") };"));
        Add(rowsFile,"no point source refused",false,Change(Change(Change(rowValues,"includePoints","false"),"includeBlocks","false"),"includeCogoPoints","false"));
        probes.Add(new("station rounding",rowsFile,true,Change(rowValues,"roundTo","0.1"),
            "return new { success=true, rounded=RoundStation(30.04), up=RoundStation(30.06) };",
            result=> { Near(result,"rounded",30.0,1e-9); Near(result,"up",30.1,1e-9); }));
        // Row at 10, stray points every 0.8-0.9 m that chain it to a row at 15.5: one 5.7 m group.
        const string chained="var pts=new (double station,double offset,int index)[] {(10.0,-5,0),(10.1,0,1),(10.2,5,2),"
            +"(11.0,30,3),(11.9,30,4),(12.8,30,5),(13.7,30,6),(14.6,30,7),(15.5,-5,8),(15.6,0,9),(15.7,5,10)};";
        probes.Add(new("long group cut at its largest gap instead of rejected",rowsFile,true,rowValues,
            chained+"var built=BuildRows(pts); var whole=GroupRows(pts);"
            +"return new { success=whole.Count==1 && EvaluateRow(whole[0]).rejection==\"station spread above maxRowSpread\""
            +" && built.Count==2 && built.All(b=>b.origin==\"split\" && EvaluateRow(b.row).rejection==null)"
            +" && built[0].row.Count==4 && built[1].row.Count==7 };"));
        probes.Add(new("splitting can be turned off",rowsFile,true,Change(rowValues,"splitLongGroups","false"),
            chained+"var built=BuildRows(pts);"
            +"return new { success=built.Count==1 && built[0].origin==\"row\" && EvaluateRow(built[0].row).rejection==\"station spread above maxRowSpread\" };"));
        // Left half measured at 50, right half at 53: neither is a row alone with minPoints 4 and requireCrossing.
        const string halves="var pts=new (double station,double offset,int index)[] {(50.0,-3,0),(50.1,-5,1),(50.2,-7,2),(53.0,3,3),(53.1,5,4),(53.2,7,5)};";
        var crossing4=Change(Change(rowValues,"minPoints","4"),"requireCrossing","true");
        probes.Add(new("halves measured a few metres apart joined into one row",rowsFile,true,crossing4,
            halves+"var built=BuildRows(pts); var r=EvaluateRow(built[0].row);"
            +"return new { success=built.Count==1 && built[0].origin==\"joined\" && r.rejection==null && r.left==3 && r.right==3,"
            +" left=MedianStation(built[0].row.Where(p=>p.offset<0).Select(p=>p.station)).Value, right=MedianStation(built[0].row.Where(p=>p.offset>0).Select(p=>p.station)).Value };",
            result=> { Near(result,"left",50.1,1e-9); Near(result,"right",53.1,1e-9); }));
        probes.Add(new("joining can be turned off",rowsFile,true,Change(crossing4,"joinHalfRows","false"),
            halves+"var built=BuildRows(pts);"
            +"return new { success=built.Count==2 && built.All(b=>b.origin==\"row\" && EvaluateRow(b.row).rejection==\"too few points\") };"));
        probes.Add(new("a row that is a row on its own is not joined",rowsFile,true,Change(rowValues,"requireCrossing","true"),
            "var pts=new (double station,double offset,int index)[] {(70.0,-4,0),(70.1,0,1),(70.2,4,2),(72.0,-6,3),(72.1,-8,4),(72.2,-9,5)};"
            +"var built=BuildRows(pts);"
            +"return new { success=built.Count==2 && built[0].origin==\"row\" && EvaluateRow(built[0].row).rejection==null && built[1].origin==\"row\" };"));
        probes.Add(new("points near the alignment count on neither side",rowsFile,true,Change(rowValues,"requireCrossing","true"),
            "var row=new List<(double station,double offset,int index)>{(60,-0.2,0),(60.1,3,1),(60.2,6,2)};"
            +"var r=EvaluateRow(row); return new { success=r.rejection==\"points on one side only\" && r.left==0 && r.right==2 };"));
        probes.Add(new("matching points count offsets repeated in neighbouring rows",rowsFile,true,rowValues,
            "var rowsInOrder=new List<List<(double station,double offset,int index)>>();"
            +"foreach(var s in new[]{0.0,25,50,60,75,100}) rowsInOrder.Add(s==60"
            +" ? new List<(double station,double offset,int index)>{(s,-11,0),(s,17.1,1),(s,23,2)}"
            +" : new List<(double station,double offset,int index)>{(s,-3.1,0),(s,3.0+s/1000,1),(s,5.2,2)});"
            +"var m=MatchingPoints(rowsInOrder);"
            +"return new { success=m.SequenceEqual(new[]{3,3,3,0,3,3}) };"));
        probes.Add(new("attribute values filter by tag",rowsFile,true,
            Change(Change(Change(rowValues,"attributeFilter","\" aROK* | uTSZeL \""),"excludeAttributes","\"Fa\""),"attributeTags","\"Megj*\""),
            "return new { success=attributesMatch(new[]{(\"Pontszám\",\"60001\"),(\"Megjegyzés\",\" aROKaLJa \")})"
            +" && attributesMatch(new[]{(\"MEGJEGYZÉS\",\"utszel\")})"
            +" && !attributesMatch(new[]{(\"Megjegyzés\",\"Fa\")})"
            +" && !attributesMatch(new[]{(\"Pontkód\",\"aROK\")})"
            +" && !attributesMatch(new (string tag,string value)[0])"
            +" && !tagChecked(\"Pontkód\") && tagChecked(\"megjegyzés\") };"));
        probes.Add(new("empty attribute filters keep every point",rowsFile,true,rowValues,
            "return new { success=attributesMatch(new (string tag,string value)[0]) && attributesMatch(new[]{(\"X\",\"Fa\")}) && tagChecked(\"anything\") };"));
        probes.Add(new("excluded attribute values drop the point",rowsFile,true,Change(rowValues,"excludeAttributes","\"Fa|Kerites*\""),
            "return new { success=!attributesMatch(new[]{(\"Megjegyzés\",\"Kerites kint\")}) && attributesMatch(new[]{(\"Megjegyzés\",\"PaDKa\")}) };"));
        Add(rowsFile,"too many attribute patterns refused",false,Change(rowValues,"attributeFilter",
            "string.Join(\"|\",Enumerable.Range(0,101).Select(i=>\"A\"+i))"));
        Add(rowsFile,"control characters in attribute filter refused",false,Change(rowValues,"attributeTags","\"Megj\\n\""));
        Add(rowsFile,"control characters in elevation tag refused",false,Change(rowValues,"elevationAttributeTag","\"Mag\\n\""));
        probes.Add(new("heights are read with a decimal point or comma, anything else is no height",rowsFile,true,rowValues,
            "return new { success=ParseElevation(\"101.25\")==101.25 && ParseElevation(\" 101,25 \")==101.25 && ParseElevation(\"-0,5\")==-0.5"
            +" && ParseElevation(\"98\")==98 && ParseElevation(\"\")==null && ParseElevation(null)==null && ParseElevation(\"1.234,5\")==null"
            +" && ParseElevation(\"12 m\")==null && ParseElevation(\"NaN\")==null && ParseElevation(\"1e3\")==null && !withElevations };"));
        probes.Add(new("naming a height attribute turns the elevations on",rowsFile,true,Change(rowValues,"elevationAttributeTag","\" Magasság \""),
            "return new { success=withElevations && elevationTag==\"Magasság\" };"));
        probes.Add(new("slope between neighbouring points across the road",rowsFile,true,Change(rowValues,"includeElevations","true"),
            // 4 m apart rising 0.10 m, then 3 m east and 4 m north (5 m) falling 0.25 m, then a point without a height, then one on the same spot.
            "var s=NeighbourSlopes(new (double x,double y,double? z)[]{(0,0,100.00),(4,0,100.10),(7,4,99.85),(9,4,null),(9,4,99.0)});"
            +"return new { success=withElevations && s.Count==5"
            +" && Math.Abs(s[0].distance.Value-4)<1e-12 && Math.Abs(s[0].height.Value-0.10)<1e-9 && Math.Abs(s[0].slopePercent.Value-2.5)<1e-7"
            +" && Math.Abs(s[1].distance.Value-5)<1e-12 && Math.Abs(s[1].height.Value+0.25)<1e-9 && Math.Abs(s[1].slopePercent.Value+5.0)<1e-7"
            +" && Math.Abs(s[2].distance.Value-2)<1e-12 && s[2].height==null && s[2].slopePercent==null"
            +" && s[3].distance.Value==0 && s[3].height==null && s[3].slopePercent==null"
            +" && s[4].distance==null && s[4].height==null && s[4].slopePercent==null };"));
        probes.Add(new("two points on one spot give a height difference but no slope",rowsFile,true,rowValues,
            "var s=NeighbourSlopes(new (double x,double y,double? z)[]{(5,5,10.0),(5,5,10.5)});"
            +"return new { success=s[0].distance.Value==0 && Math.Abs(s[0].height.Value-0.5)<1e-12 && s[0].slopePercent==null };"));
        probes.Add(new("on one spot a height beats none and a measured height beats a symbol's 0",rowsFile,true,rowValues,
            "return new { success=MergeHeight(null,97.5)==97.5 && MergeHeight(97.5,null)==97.5 && MergeHeight(null,null)==null"
            +" && MergeHeight(0.0,97.5)==97.5 && MergeHeight(97.5,0.0)==97.5 && MergeHeight(0.0,0.0)==0.0 && MergeHeight(null,0.0)==0.0"
            +" && MergeHeight(0.0,null)==0.0 && MergeHeight(97.5,98.25)==97.5 && MergeHeight(-0.0,-1.5)==-1.5 };"));
        probes.Add(new("two different heights on one spot disagree, a 0 or a missing height does not",rowsFile,true,rowValues,
            "return new { success=HeightsDisagree(97.5,98.25) && HeightsDisagree(97.5,97.502) && !HeightsDisagree(97.5,97.5004)"
            +" && !HeightsDisagree(97.5,0.0) && !HeightsDisagree(0.0,97.5) && !HeightsDisagree(null,97.5) && !HeightsDisagree(97.5,null)"
            +" && !HeightsDisagree(null,null) && IsZeroHeight(0.0) && IsZeroHeight(-0.0) && !IsZeroHeight(null) && !IsZeroHeight(0.001) };"));

        probes.Add(new("literal filters preserve spaces and punctuation across tags", rowsFile, true,
            Change(rowValues, "codes", """new string[] {"a"," A ","K*","尾|B"}"""),
            """
            return new { success = attributesMatch(new[]{("K","a")}) && !attributesMatch(new[]{("K","A")})
                && attributesMatch(new[]{("RawDescription"," A ")}) && attributesMatch(new[]{("K","K*")})
                && !attributesMatch(new[]{("K","K7")}) && attributesMatch(new[]{("K","尾|B")})
                && !attributesMatch(new[]{("K","B")}) && !attributesMatch(new (string tag,string value)[0]) };
            """));
        probes.Add(new("survey code and pattern must match on the same tag", rowsFile, true,
            Change(Change(rowValues, "codes", """new string[] {"a","B"}"""), "attributeFilter", "\"B*\""),
            """
            return new { success = !attributesMatch(new[]{("X","a"),("Y","Beta")})
                && attributesMatch(new[]{("K","B")}) };
            """));

        var stringsFile = "surfaces/create_breaklines_from_survey_strings.skill.md";
        var strings = new Dictionary<string, string> { ["polylineLayer"] = "\"Projected\"", ["codeAttributeTag"] = "\"KÓD\"" };
        probes.Add(new("same point is kept for different survey strings", stringsFile, true, strings,
            """
            Collect(5, 6, 8, "S", "a");
            Collect(5, 6, 8, "s", "b");
            Collect(5, 6, 8, " S ", "c");
            Collect(5, 6, 10, "S", "d");
            Collect(5, 6, 8, "", "e");
            Collect(5, 6, 8, null, "f");
            Collect(10, 6, 9, "S", "g");
            var grouped = points.GroupBy(p => p.key, keyComparer);
            return new { success = points.Count == 4 && grouped.Count() == 3 && grouped.First().Count() == 2
                && points[0].z == 8 && duplicates == 1 && heightConflicts == 1 && withoutCode == 2 };
            """));
        probes.Add(new("opt in to trim and ignore case in survey grouping", stringsFile, true, Change(strings, "exactCodes", "false"),
            """
            Collect(1, 2, 4, " S ", "a");
            Collect(1, 2, 4, "s", "b");
            Collect(4, 2, 4, "s", "c");
            return new { success = duplicates == 1 && points.Count == 2 && points.GroupBy(p => p.key, keyComparer).Count() == 1 };
            """));
        probes.Add(new("wildcard and xref rules stay on layers", stringsFile, true,
            Change(Change(strings, "codeAttributeTag", "\"\""), "codeFilter", "\"K*\""),
            """
            Collect(3, 5, 0, "A|kerb", "a");
            Collect(3, 5, 0, "A|KERB", "b");
            Collect(3, 5, 0, "B|KERB", "c");
            Collect(3, 5, 0, "B|road", "d");
            return new { success = !usingCodes && points.Count == 2 && duplicates == 1 && filteredOut == 1 };
            """));
        probes.Add(new("literal COGO values imply code mode", stringsFile, true,
            Change(Change(strings, "codeAttributeTag", "\"\""), "codes", """new string[] { "K*", " X|? " }"""),
            """
            Collect(1, 1, 4, "K1", "a");
            Collect(1, 1, 4, "K*", "b");
            Collect(1, 1, 4, " X|? ", "c");
            Collect(1, 1, 4, "X|?", "d");
            return new { success = usingCodes && points.Count == 2 && filteredOut == 2 && points[1].key == " X|? " };
            """));
        probes.Add(new("survey codes do not acquire xref prefix rules", stringsFile, true, Change(strings, "codeFilter", "\"K*\""),
            """
            Collect(1, 1, 4, "A|K1", "a");
            Collect(1, 1, 4, "K1", "b");
            return new { success = filteredOut == 1 && points.Single().key == "K1"
                && ParseNumber(" 25,8 ") == 25.8 && ParseNumber("25.8") == 25.8 && ParseNumber("1.234,56") == null };
            """));
        Add(stringsFile, "literal blank code rejected", false, Change(strings, "codes", "new string[] { \"  \" }"));
        Add(stringsFile, "codes without coded sources", false, Change(Change(strings, "includeCogoPoints", "false"), "includeBlocks", "false"));

        var layoutFile = "sections/plan_section_sheet_fit.skill.md";
        var sheetInputs = new Dictionary<string, string> {
            ["sampleLineGroupHandle"] = "\"A\"", ["referenceSourceHandle"] = "\"2B\"",
            ["templatePath"] = "\"Template.dwt\"", ["sectionViewStyleName"] = "\"断面\""
        };
        Add(layoutFile, "paper and band conversion implicit", true, sheetInputs);
        Add(layoutFile, "viewport check needs a single layout", false, Change(sheetInputs, "checkViewportHandle", "\"B3\""));
        Add(layoutFile, "viewport check on a named layout", true,
            Change(Change(sheetInputs, "checkViewportHandle", "\"B3\""), "layoutNames", "\"単面\""));
        Add(layoutFile, "paper calibration needs a single layout", false,
            Change(Change(sheetInputs, "paperMmPerUnit", "1.0"), "layoutNames", "\"A|B\""));
        Add(layoutFile, "calibrated plate", true, Change(Change(sheetInputs, "paperMmPerUnit", "25.4"), "layoutNames", "\"A\""));
        Add(layoutFile, "invalid band calibration", false, Change(sheetInputs, "bandMmPerUnit", "-1.0"));
        var groupFile = "sections/create_section_view_group.skill.md";
        var groupInputs = new Dictionary<string, string> {
            ["sampleLineGroupHandle"] = "\"A\"", ["insertionX"] = "0.0", ["insertionY"] = "0.0"
        };
        Add(groupFile, "draft without template", true, groupInputs);
        Add(groupFile, "draft has no template viewport", false, Change(groupInputs, "checkViewportHandle", "\"A1\""));
        Add(groupFile, "draft has no sheet calibration", false, Change(groupInputs, "bandMmPerUnit", "1.0"));
        Add(groupFile, "calibrated named placement", true, Change(Change(Change(groupInputs,
            "templatePath", "\"Template.dwt\""), "layoutName", "\"A\""), "paperMmPerUnit", "25.4"));

        var plotFile = "drawing/plot_view_image.skill.md";
        probes.Add(new("pixel media names and custom drivers", plotFile, true, new() { ["deviceName"] = "\"図面 JPEG.pc3\"" },
            """
            return new { success = extension == "jpg" && pixelSize.IsMatch("Raster_(1600.00_x_1280.00_Pixels)")
                && pixelSize.IsMatch("800,00 × 600,00 px") && pixelSize.IsMatch("900x600px")
                && !pixelSize.IsMatch("DIN 210 x 297 mm") && !pixelSize.IsMatch("900.5 x 600 px")
                && !pixelSize.IsMatch("400x300 pixelsomething") };
            """));
        probes.Add(new("custom raster PC3 format and language independent model tab", plotFile, true,
            new() { ["deviceName"] = "\"Geodézia.pc3\"", ["imageFormat"] = "\"jpg\"", ["modelSpace"] = "true" },
            "return new { success = extension == \"jpg\" };"));
        Add(plotFile, "cannot request a named sheet and the model tab", false,
            new() { ["modelSpace"] = "true", ["layoutName"] = "\"L-1\"" });
        Add(plotFile, "wrong custom image extension", false, new() { ["imageFormat"] = "\"pdf\"" });

        var imagesFile = "gis/insert_georeferenced_images.skill.md";
        const string worldTail = """
            var valid = worldDecimalSeparator == "," ? "152,25" : "152.25";
            var other = worldDecimalSeparator == "." ? "152,25" : "152.25";
            return new { success = ReadWorldNumber(valid, out var v) && v == 152.25 &&
                !ReadWorldNumber(other, out _) && !ReadWorldNumber("1.234,56", out _) &&
                ReadWorldNumber("-12e-2", out var d) && d == -0.12 && !ReadWorldNumber("NaN", out _) };
            """;
        probes.Add(new("invariant world file by default", imagesFile, true, new(), worldTail));
        probes.Add(new("explicit decimal comma world file", imagesFile, true, new() { ["worldDecimalSeparator"] = "\",\"" }, worldTail));
        Add(imagesFile, "unknown decimal separator", false, new() { ["worldDecimalSeparator"] = "\" \"" });

        var trees=new List<SyntaxTree>();
        for(var index=0;index<probes.Count;index++)
        {
            var probe=probes[index];
            var text=File.ReadAllText(Path.Combine(root,"skills",probe.File.Replace('/',Path.DirectorySeparatorChar)));
            var code=Regex.Match(text,"```csharp\\s*\\r?\\n([\\s\\S]*?)\\r?\\n```").Groups[1].Value;
            var boundary=code.IndexOf("// Host access starts here.",StringComparison.Ordinal);
            if(boundary<0) throw new InvalidOperationException(probe.File+" needs a validation/host boundary.");
            var source="using System; using System.Linq; using System.Collections.Generic; public static class Probe"+index+" { "
                +"static object RejectWrite(string reason, object details = null) => new { success=false, error=reason, details }; public static object Run(){\n"
                +code[..boundary]+"\n"+(probe.Tail??"return new {success=true};")+"\n}}";
            var syntax=CSharpSyntaxTree.ParseText(source,new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();
            foreach(var (name,value) in probe.Values)
            {
                var variable=syntax.DescendantNodes().OfType<VariableDeclaratorSyntax>().Single(n=>n.Identifier.ValueText==name);
                syntax=syntax.ReplaceNode(variable.Initializer!.Value,SyntaxFactory.ParseExpression(value));
            }
            trees.Add(CSharpSyntaxTree.Create((CompilationUnitSyntax)syntax,path:probe.Name));
        }
        var compilation=CSharpCompilation.Create("EngineeringSkillInputProbes",trees,references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream=new MemoryStream();
        var emitted=compilation.Emit(stream);
        if(!emitted.Success) throw new InvalidOperationException(string.Join("\n",emitted.Diagnostics.Where(d=>d.Severity==DiagnosticSeverity.Error)));
        stream.Position=0;
        var context=new AssemblyLoadContext("engineering-skill-inputs",isCollectible:true);
        try
        {
            var assembly=context.LoadFromStream(stream);
            for(var index=0;index<probes.Count;index++)
            {
                var probe=probes[index];
                var result=assembly.GetType("Probe"+index)!.GetMethod("Run",BindingFlags.Public|BindingFlags.Static)!.Invoke(null,null)!;
                var succeeded=(bool)Property(result,"success")!;
                if(succeeded!=probe.Expected) throw new InvalidOperationException(probe.Name+": unexpected success="+succeeded);
                probe.Check?.Invoke(result);
            }
        }
        finally {context.Unload();}
        Console.WriteLine($"Engineering skill input/statistics validation passed {probes.Count} host-free cases (native Civil behavior not tested).");

        void Add(string file,string name,bool expected,Dictionary<string,string> values)=>probes.Add(new(name,file,expected,values));
    }
    private static Dictionary<string,string> Change(Dictionary<string,string> original,string key,string value)=>new(original){[key]=value};
    private static object? Property(object value,string name)=>value.GetType().GetProperty(name)!.GetValue(value);
    private static void Near(object value,string name,double expected,double relativeTolerance=1e-10)
    {
        var actual=Convert.ToDouble(Property(value,name));
        if(!Double.IsFinite(actual) || Math.Abs(actual-expected)>relativeTolerance*Math.Max(1,Math.Abs(expected)))
            throw new InvalidOperationException(name+": expected "+expected+", actual "+actual);
    }
    private static void Equal(object value,string name,int expected)
    {
        if(Convert.ToInt32(Property(value,name))!=expected) throw new InvalidOperationException(name+": unexpected count.");
    }
}
