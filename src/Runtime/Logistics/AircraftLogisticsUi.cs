using System;
using System.Collections.Generic;
using System.Linq;
using CarrierOperations.Runtime.Inventory;
using CarrierOperations.Runtime.Persistence;
using CarrierOperations.Runtime.Stations;
using CarrierOperations.Runtime.UI;
using PavonisInteractive.TerraInvicta;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace CarrierOperations.Runtime.Logistics
{
    public sealed class AircraftLogisticsUi : MonoBehaviour
    {
        private sealed class Caption { internal TMP_Text Text; internal string Chinese, English; }
        private readonly List<Caption> captions = new List<Caption>();
        private readonly HashSet<string> selected = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<Button> aircraftButtons = new List<Button>();
        private readonly List<TMP_Text> aircraftLabels = new List<TMP_Text>();
        private readonly string[] rowIds = new string[8];
        private List<AviationHost> hosts = new List<AviationHost>(), destinations = new List<AviationHost>();
        private List<Tuple<HangarComplement,StoredAircraft>> aircraft = new List<Tuple<HangarComplement,StoredAircraft>>();
        private AviationHost source, destination;
        private TransferPreview preview;
        private HashSet<string> movable = new HashSet<string>(StringComparer.Ordinal);
        private string sourceId, destinationId, language, context;
        private TMP_Dropdown sourceDropdown, destinationDropdown;
        private TMP_Text summary, capacity, message, pageLabel;
        private Button execute, refit, review, fill, previousPage, nextPage;
        private float nextUpdate, nextRoster;
        private long revision = -1;
        private int page;
        private AircraftTransferQuote accepted;
        private static string L(string zh, string en) { return AviationText.Choose(zh, en); }
        private TIFactionState Faction { get { return GameControl.control == null ? null : GameControl.control.activePlayer; } }

        internal static void Show(Transform parent, string ownerId)
        {
            if (parent == null || !CarrierSaveIntegration.IsCampaignReady) return;
            Transform previous = parent.Find("CO_AircraftLogistics");
            AircraftLogisticsUi panel;
            if (previous != null) panel = previous.GetComponent<AircraftLogisticsUi>();
            else
            {
                GameObject host = new GameObject("CO_AircraftLogistics", typeof(RectTransform), typeof(Image), typeof(AircraftLogisticsUi));
                host.transform.SetParent(parent, false); panel = host.GetComponent<AircraftLogisticsUi>(); panel.Build();
            }
            panel.sourceId = ownerId; panel.destinationId = null; panel.selected.Clear(); panel.accepted = null; panel.page = 0;
            panel.message.text = ""; panel.context = null; panel.revision = -1; panel.nextRoster = 0;
            panel.gameObject.SetActive(true); panel.transform.SetAsLastSibling(); panel.Refresh(true);
        }
        private void Update()
        {
            if (!Main.Active || !CarrierSaveIntegration.IsCampaignReady || Faction == null) { gameObject.SetActive(false); return; }
            if (Time.unscaledTime < nextUpdate) return;
            nextUpdate = Time.unscaledTime + .5f;
            try { Refresh(false); } catch (Exception e) { message.text = e.Message; execute.interactable = false; }
        }
        private static string Location(AviationHost host)
        {
            if(host==null)return "";
            if(host.IsAirport) return host.Module.hab.barycenter == null ? "" : host.Module.hab.barycenter.displayName;
            if(host.Ship==null || host.Ship.fleet==null)return "";
            if(host.Ship.fleet.dockedAtHab && host.Ship.fleet.ref_hab!=null)return host.Ship.fleet.ref_hab.displayName;
            return host.Ship.fleet.ref_orbit==null?"":host.Ship.fleet.ref_orbit.displayName;
        }
        private static string HostContext(AviationHost host)
        {
            if(host==null)return "none";
            return host.Id+"|"+host.Name+"|"+Location(host)+"|"+AircraftTransfer.Available(host)+"|"+
                (host.IsAirport?StationHangars.Tier(host.Module).ToString():
                 host.Ship.fleet==null?"none":host.Ship.fleet.ID+"/"+host.Ship.fleet.landed+"/"+host.Ship.fleet.dockedAtHab);
        }
        private void Refresh(bool force)
        {
            using(AviationPerformance.Measure("logistics.refresh"))
            {
                source=AircraftTransfer.Resolve(Faction,sourceId);
                if(source==null){gameObject.SetActive(false);return;}
                bool languageChanged=language!=Loc.CurrentLanguage;
                bool inventoryChanged=revision!=CarrierInventory.Revision;
                bool rosterDue=force || languageChanged || inventoryChanged || Time.unscaledTime>=nextRoster;
                if(rosterDue)
                {
                    hosts=AircraftTransfer.Hosts(Faction);
                    destinations=hosts.Where(h=>AircraftTransfer.Connected(source,h)).ToList();
                    nextRoster=Time.unscaledTime+5;
                    if(!destinations.Any(h=>h.Id==destinationId))
                    { destinationId=destinations.Count==0?null:destinations[0].Id; selected.Clear(); accepted=null; }
                }
                destination=AircraftTransfer.Resolve(Faction,destinationId);
                string updated=CarrierInventory.Revision+"/"+Loc.CurrentLanguage+"/"+HostContext(source)+"/"+HostContext(destination)+"/"+
                    AircraftTransfer.Connected(source,destination);
                if(!force && !rosterDue && updated==context)return;
                // A different airport's transaction or a language change only
                // redraws the view. Execute revalidates this quote's endpoints.
                context=updated; revision=CarrierInventory.Revision; language=Loc.CurrentLanguage;
                foreach(Caption caption in captions) if(caption.Text!=null) caption.Text.text=L(caption.Chinese,caption.English);
                aircraft=source.Stock==null?new List<Tuple<HangarComplement,StoredAircraft>>() :
                    source.Stock.hangars.OrderBy(h=>h.slot).SelectMany(h=>h.aircraft.Where(p=>!p.requiresRebuild)
                        .OrderBy(p=>p.flightNumber).Select(p=>System.Tuple.Create(h,p))).ToList();
                AviationUiWidgets.Options(sourceDropdown,hosts.Select(h=>h.Name+" · "+Location(h)).ToList(),hosts.FindIndex(h=>h.Id==sourceId));
                AviationUiWidgets.Options(destinationDropdown,destinations.Select(h=>h.Name+" · "+L("空位 ","Free ")+AircraftTransfer.Capacity(h).Free+" · "+Location(h)).ToList(),destinations.FindIndex(h=>h.Id==destinationId));
                if(destinations.Count==0)destinationDropdown.captionText.text=L("没有可达的接收方","No eligible destination");
                UpdateSelection();
            }
        }
        private void UpdateSelection()
        {
            using(AviationPerformance.Measure("logistics.selection"))
            {
                preview=AircraftTransfer.Preview(Faction,sourceId,destinationId,selected.OrderBy(id=>id));
                movable=new HashSet<string>(preview.MovableIds,StringComparer.Ordinal);
                int removed=selected.RemoveWhere(id=>!movable.Contains(id));
                if(removed>0)
                {
                    accepted=null; message.text=L("部分飞机已不可调拨，选择已更新。","Some aircraft are no longer available; the selection was updated.");
                    preview=AircraftTransfer.Preview(Faction,sourceId,destinationId,selected.OrderBy(id=>id));
                }
                DrawRows(); DrawSummary();
            }
        }
        private void DrawSummary()
        {
            int ready=source.IsAirport && source.Stock!=null && source.Stock.stationRecoveryDays>0?0:aircraft.Count(a=>a.Item2.Ready);
            summary.text=L("调出方：现有 ","Source: aircraft ")+aircraft.Count+L(" · 就绪 "," · Ready ")+ready+
                L(" · 已选 "," · Selected ")+selected.Count+
                (source.IsAirport && source.Stock!=null && source.Stock.stationRecoveryDays>0?L(" · 机场整备剩余 "," · Airbase service ")+source.Stock.stationRecoveryDays+L(" 天"," days"):"");
            TransferCapacity c=preview.Capacity;
            capacity.text=destination==null?L("需停靠本派系空港，或位于地面机场覆盖的交互轨道。","Dock at your airbase or hold in an interface orbit covered by your surface airbase."):
                L("调入方：容量 ","Destination: capacity ")+c.Total+L(" · 已有 "," · Occupied ")+c.Occupied+
                L(" · 订单占位 "," · Reserved ")+c.Reserved+L(" · 可用空位 "," · Free ")+c.Free+
                (c.OrderBlocked>0?L(" · 暂受订单阻塞 "," · Blocked by squadron orders ")+c.OrderBlocked:"")+"\n"+
                L("所选可接收 ","Selected aircraft accepted ")+preview.SelectedAccepted+" / "+selected.Count+
                L(" · 调拨后可用空位 "," · Free after transfer ")+Math.Max(0,c.Free-preview.SelectedAccepted)+
                L(" · 可调入的兼容飞机 "," · Compatible movable aircraft ")+preview.CompatibleAvailable;
            capacity.color=selected.Count>preview.SelectedAccepted?new Color(1,.74f,.42f,1):Color.white;
            refit.interactable=source.Stock!=null;
            fill.interactable=preview.Connected && preview.CompatibleAvailable>0;
            review.interactable=selected.Count>0 && preview.SelectedAccepted==selected.Count;
            execute.interactable=accepted!=null && review.interactable;
        }
        private string PlaneState(StoredAircraft plane)
        {
            if(source.IsAirport && source.Stock!=null && source.Stock.stationRecoveryDays>0)return L("机场整备 ","Airbase service ")+source.Stock.stationRecoveryDays+L("天","d");
            if(plane.receptionDays>0)return L("接收整备 ","Reception ")+plane.receptionDays+L("天","d");
            if(plane.launched || !String.IsNullOrEmpty(plane.deployedBattleId))return L("出击中","Deployed");
            if(plane.pending!=null || plane.refitHours>0)return L("改装中","Refitting");
            if(!movable.Contains(plane.aircraftId) && plane.Ready)return L("订单占用或路线不可用","Reserved by work / route unavailable");
            return plane.Ready?L("就绪","Ready"):L("受损／缺少补给","Damaged / needs supplies");
        }
        private void DrawRows()
        {
            page=Math.Max(0,Math.Min(page,Math.Max(0,(aircraft.Count-1)/8)));
            pageLabel.text=(page+1)+" / "+Math.Max(1,(aircraft.Count+7)/8);
            previousPage.interactable=page>0; nextPage.interactable=(page+1)*8<aircraft.Count;
            for(int row=0;row<8;row++)
            {
                int index=page*8+row; bool visible=index<aircraft.Count;
                if(aircraftButtons[row].gameObject.activeSelf!=visible)aircraftButtons[row].gameObject.SetActive(visible);
                rowIds[row]=visible?aircraft[index].Item2.aircraftId:null; if(!visible)continue;
                HangarComplement hangar=aircraft[index].Item1; StoredAircraft plane=aircraft[index].Item2;
                bool chosen=selected.Contains(plane.aircraftId);
                aircraftLabels[row].text=(chosen?L("已选  ","Selected  "):"")+hangar.callsign+"-"+plane.flightNumber+
                    "  "+AviationText.FighterShort(plane.installed.tier)+" · "+PlaneState(plane);
                AviationUiWidgets.Selection(aircraftButtons[row],chosen,movable.Contains(plane.aircraftId));
            }
        }
        private void SelectSource(int index)
        {
            if(index<0 || index>=hosts.Count || sourceId==hosts[index].Id)return;
            sourceId=hosts[index].Id; destinationId=null; selected.Clear(); accepted=null; page=0; message.text=""; Refresh(true);
        }
        private void SelectDestination(int index)
        {
            if(index<0 || index>=destinations.Count || destinationId==destinations[index].Id)return;
            destinationId=destinations[index].Id; selected.Clear(); accepted=null; message.text=""; Refresh(true);
        }
        private void Toggle(int row)
        {
            string id=rowIds[row]; if(id==null)return;
            if(!selected.Add(id))selected.Remove(id); accepted=null; message.text=""; UpdateSelection();
        }
        private void Fill()
        {
            using(AviationPerformance.Measure("logistics.fill"))
            {
                selected.Clear(); accepted=null;
                foreach(string id in AircraftTransfer.BestFit(Faction,sourceId,destinationId,512))selected.Add(id);
                message.text=selected.Count==0?L("没有可以调入的兼容飞机或空机位。","No compatible movable aircraft or free berths."):""; UpdateSelection();
            }
        }
        private void Review()
        {
            accepted=null;
            try
            {
                accepted=AircraftTransfer.Quote(Faction,sourceId,destinationId,selected.OrderBy(id=>id));
                message.text=L("调拨 ","Transfer ")+selected.Count+L(" 架，无建造费；接收方整备后剩余冷却 "," aircraft, no construction charge; reception cooldown ")+
                    accepted.ReceptionDays+L(" 天。请确认。"," days. Confirm to proceed.");
            }
            catch(Exception e){message.text=e.Message;}
            DrawSummary();
        }
        private void Confirm()
        {
            try
            {
                AircraftTransfer.Execute(Faction,accepted); selected.Clear();
                message.text=L("调拨完成。接收整备开始，飞机编号按接收分队分配。","Transfer complete. Reception started; aircraft use their receiving squadron's free flight numbers.");
            }
            catch(Exception e){message.text=e.Message;}
            accepted=null; Refresh(true);
        }
        private void Build()
        {
            RectTransform rect=GetComponent<RectTransform>(); rect.anchorMin=rect.anchorMax=new Vector2(.5f,.5f);
            rect.sizeDelta=new Vector2(860,730); GetComponent<Image>().color=new Color(.035f,.065f,.085f,.99f);
            Text("Title",18,-12,770,32,23,"航空后勤：调拨与换装","Aviation logistics: transfer and refit");
            ButtonAt("Close","×","×",806,-12,36,delegate{gameObject.SetActive(false);});
            Text("FromLabel",18,-58,90,36,19,"调出","From");
            Text("ToLabel",18,-102,90,36,19,"调入","To");
            sourceDropdown=AviationUiWidgets.Dropdown(transform,"Source",100,-58,742,36,SelectSource);
            destinationDropdown=AviationUiWidgets.Dropdown(transform,"Destination",100,-102,742,36,SelectDestination);
            summary=Text("Summary",18,-150,824,48,18,"","");
            capacity=Text("Capacity",18,-198,824,76,18,"","");
            for(int i=0;i<8;i++)
            {
                int row=i; Button button=ButtonAt("Aircraft"+i,"","",18,-282-i*34,824,delegate{Toggle(row);});
                button.GetComponent<RectTransform>().sizeDelta=new Vector2(824,31);
                aircraftButtons.Add(button); aircraftLabels.Add(button.GetComponentInChildren<TMP_Text>());
                aircraftLabels[i].alignment=TextAlignmentOptions.MidlineLeft;
                aircraftLabels[i].textWrappingMode=TextWrappingModes.NoWrap;
            }
            previousPage=ButtonAt("PreviousPage","上一页","Previous",18,-563,112,delegate{page--;DrawRows();});
            pageLabel=Text("Page",140,-563,80,32,18,"","");
            nextPage=ButtonAt("NextPage","下一页","Next",230,-563,112,delegate{page++;DrawRows();});
            fill=ButtonAt("Fill","补满接收方","Fill destination",360,-563,210,Fill);
            ButtonAt("Clear","清除选择","Clear selection",590,-563,252,delegate{selected.Clear();accepted=null;message.text="";UpdateSelection();});
            message=Text("Message",18,-607,824,60,18,"","");
            refit=ButtonAt("Refit","飞机换装与退役","Refit / retire aircraft",18,-679,272,delegate{
                string owner=sourceId;gameObject.SetActive(false);AircraftRefitUi.Show(transform.parent,owner);});
            review=ButtonAt("Review","查看调拨方案","Review transfer",310,-679,252,Review);
            execute=ButtonAt("Execute","确认调拨","Confirm transfer",582,-679,260,Confirm);
        }
        private TMP_Text Text(string name,float x,float y,float width,float height,float size,string zh,string en)
        {
            GameObject host=new GameObject(name,typeof(RectTransform),typeof(TextMeshProUGUI));host.transform.SetParent(transform,false);
            TMP_Text label=host.GetComponent<TMP_Text>();label.font=Loc.CurrentBodyFont;AviationText.TrackFont(label);
            label.fontSize=size;label.color=Color.white;label.raycastTarget=false;
            label.textWrappingMode=TextWrappingModes.Normal;label.overflowMode=TextOverflowModes.Ellipsis;
            Place(host.GetComponent<RectTransform>(),x,y,width,height);
            if(zh.Length>0){captions.Add(new Caption{Text=label,Chinese=zh,English=en});label.text=L(zh,en);}return label;
        }
        private Button ButtonAt(string name,string zh,string en,float x,float y,float width,UnityAction click)
        {
            GameObject host=new GameObject(name,typeof(RectTransform),typeof(Image),typeof(Button));host.transform.SetParent(transform,false);
            Place(host.GetComponent<RectTransform>(),x,y,width,36);Button button=host.GetComponent<Button>();button.targetGraphic=host.GetComponent<Image>();
            ColorBlock colors=button.colors;colors.normalColor=AviationUiWidgets.Normal;colors.highlightedColor=new Color(.27f,.43f,.49f,1);
            colors.disabledColor=new Color(.12f,.18f,.21f,.7f);button.colors=colors;
            TMP_Text label=Text(name+"Caption",0,0,width,36,18,zh,en);label.transform.SetParent(host.transform,false);
            label.alignment=TextAlignmentOptions.Midline;button.onClick.AddListener(click);return button;
        }
        private static void Place(RectTransform rect,float x,float y,float width,float height)
        {rect.anchorMin=rect.anchorMax=new Vector2(0,1);rect.pivot=new Vector2(0,1);rect.anchoredPosition=new Vector2(x,y);rect.sizeDelta=new Vector2(width,height);}
    }
}
