"use strict";
const h = React.createElement, {useEffect, useState} = React;
const div = (cls,...kids) => h("div",{className:cls},...kids);
const button = (title,fn,cls="",disabled=false) => h("button",{onClick:fn,className:cls,disabled},title);
const label = (title,control) => h("label",null,title,control);
const select = (value,options,onChange,title) => h("select",{value,"aria-label":title,onChange:e=>onChange(e.target.value)},
  options.map(o=>h("option",{key:o[0],value:o[0]},o[1])));
const names = ["Inbox","Request details","History","Notifications","Simulator","Trace","Performance"];
const icons = [
  "M3 13l3-9h12l3 9v7H3z M3 13h5l2 3h4l2-3h5",
  "M6 3h9l4 4v14H6z M9 11h7M9 15h5M14 3v5h5",
  "M4 11a8.5 8.5 0 1 1 2 7M4 5v6h5M12 7v5l3 2",
  "M5 16h14l-2-4V9a5 5 0 1 0-10 0v3z M10 19a2 2 0 0 0 4 0",
  "M4 4h16v16H4z M10 8l5 4-5 4z",
  "M3 5h6v6H3zM15 13h6v6h-6z M9 8h6a3 3 0 1 1 0 6H9a3 3 0 1 0 0 6h3",
  "M4 4v16h17M8 16v-4M13 16V6M18 16V9"
];
const icon = i => h("svg",{width:19,height:19,viewBox:"0 0 24 24",stroke:"currentColor",fill:"none",strokeWidth:1.7,
  strokeLinecap:"round",strokeLinejoin:"round","aria-hidden":true},h("path",{d:icons[i]}));
const time = value => value ? new Date(value).toLocaleTimeString() : "—";
const words = x => (x||"—").replace(/([a-z])([A-Z])/g,"$1 $2").replace("Pending Manager Approval","Manager review").replace("Pending Admin Approval","Admin review");
const pill = x => h("span",{className:"pill "+x},words(x));
const panel = (title,...kids) => h("section",null,h("h2",null,title),...kids);
const pairs = entries => div("pairs",...Object.entries(entries).map(([k,v])=>div("pair",h("small",null,k),h("strong",null,v??"—"))));
const table = (headers,rows,empty="No entries yet") => div("overflow",h("table",null,
  h("thead",null,h("tr",null,...headers.map(x=>h("th",null,x)))),
  h("tbody",null,...(rows.length?rows.map(cells=>h("tr",null,...cells.map(c=>h("td",null,c)))):[
    h("tr",null,h("td",{colSpan:headers.length,className:"empty"},empty))]))));
const defaults = {limit:10,seed:42,rate:2,cap:100,delay:1000,mode:"manual",version:1,
  weights:{approved:3,rejected:2,"no-manager":2,duplicate:1,retry:1,"lost-response":1}};
async function api(actor,path,body) {
  const res=await fetch("/api/"+path,{method:body===undefined?"GET":"POST",
    headers:{"X-Admin-Id":actor,"Content-Type":"application/json"},body:JSON.stringify(body)});
  const text=await res.text();
  if(!res.ok)throw Error(res.status+" · "+(text.slice(0,140)||res.statusText));
  return text?JSON.parse(text):null;
}

function Board(){
  const [actor,setActor]=useState("admin"), [actors,setActors]=useState([]), [view,go]=useState(0);
  const [list,setList]=useState({rows:[]}), [key,setKey]=useState(""), [details,setDetails]=useState(null);
  const [notes,setNotes]=useState([]), [sim,setSim]=useState(null), [metrics,setMetrics]=useState(null);
  const [query,filter]=useState({search:"",status:"",operation:"",page:0});
  const [reason,setReason]=useState(""), [batch,configure]=useState(defaults), [tick,refresh]=useState(0);
  const [error,setError]=useState(""), [busy,setBusy]=useState(false), [timeStamp,stamp]=useState(null);
  const operator=["admin","admin2"].includes(actor);
  const open=(id,page=1)=>{setKey(id);setDetails(null);setReason("");go(page)};
  function choose(id){
    setActor(id); setDetails(null);setList({rows:[]});setSim(null);setMetrics(null);setNotes([]);
    setError("");setKey("");setReason("");filter({search:"",status:"",operation:"",page:0});go(0);
  }
  useEffect(()=>{api("admin","actors").then(setActors).catch(e=>setError(e.message))},[]);
  useEffect(()=>{
    let active=true,timer;
    async function update(){
      try{
        const result=await api(actor,"requests?"+new URLSearchParams(query));
        const selected=key||result.rows[0]?.id;
        let next=null;
        if([1,2,5].includes(view)&&selected)next=await api(actor,"requests/"+selected);
        const extra=await (view===3?api(actor,"notices"):view===4?api(actor,"simulation"):view===6?api(actor,"metrics"):null);
        if(!active)return;
        setList(result);setDetails(next);
        if(next&&!key)setKey(selected);
        if(view===3)setNotes(extra);if(view===4)setSim(extra);if(view===6)setMetrics(extra);
        stamp(Date.now());
      }catch(e){if(active){setError(e.message);setDetails(null);stamp(null)}}
      if(active)timer=setTimeout(update,1500);
    }
    update();return ()=>{active=false;clearTimeout(timer)};
  },[actor,view,key,query,tick]);
  async function send(path,body={}){
    setBusy(true);setError("");
    try{await api(actor,path,body);setReason("");refresh(x=>x+1)}
    catch(e){setError(e.message)}finally{setBusy(false)}
  }
  const link=(id,text,page=1)=>button(text,()=>open(id,page),"link");
  const cards=div("cards",...[["Requests",list.total],["In review",list.pending],["Approved",list.approved],
    ["Rejected",list.rejected],["Failed operations",list.failed]].map(([k,v])=>div("card",h("small",null,k),h("b",null,v??"—"))));
  const dropdown=(prop,title,values)=>select(query[prop],[["",title],...values.map(x=>[x,words(x)])],
    x=>filter({...query,[prop]:x,page:0}),title);
  function inbox(){
    return h(React.Fragment,null,cards,panel("Presence confirmation",
      div("tools",h("input",{type:"search",placeholder:"Find employee or correlation",value:query.search,
        onChange:e=>filter({...query,search:e.target.value,page:0})}),
        dropdown("status","All request states",["Submitted","PendingManagerApproval","PendingAdminApproval","Approved","Rejected"]),
        dropdown("operation","All operations",["Pending","InProgress","WaitingRetry","Unconfirmed","Failed","Succeeded"])),
      table(["Employee","Movement","Request status","Operation","Attempts","Received"],
        list.rows.map(r=>[link(r.id,r.employee),words(r.kind),pill(r.status),pill(r.operation),r.attempts,time(r.received)]),
        operator?"No matches. Start a batch in Simulator to create requests.":"No visible requests match your filters."),
      div("foot",button("Previous",()=>filter({...query,page:query.page-1}),"",!query.page),"Page "+(query.page+1),
        button("Next",()=>filter({...query,page:query.page+1}),"",(query.page+1)*40>=list.total))));
  }
  function history(d){
    return panel("Request changes",table(["Time","Event","State","Operation","Actor","Revision"],
      d.history.map(x=>[time(x.at),x.event,pill(x.status),pill(x.operation),x.actor||"System",x.revision])));
  }
  function request(){
    const d=details;
    if(!d)return panel("Select a visible request",button("Open inbox",()=>go(0)));
    const act=signal=>send("requests/"+d.id+"/action",{revision:d.revision,signal,reason});
    const head=div("request",button("← Inbox",()=>go(0)),h("h2",null,d.employee),pill(d.status),pill(d.operation));
    const m=d.movement;
    if(view===2)return div("",head,history(d));
    // TODO-SDK-10 Compare the receipt key with the decision key and the owner effect count.
    if(view===5)return div("",head,panel("Correlation and idempotency",pairs({
      Correlation:d.correlation,"Simulation run":d.run,"Movement / request":d.id,"Referral message":d.message,
      "Workflow instance":d.workflow,"Release digest":d.digest,"Operation ID":d.operationId,"Decision key":d.decisionKey,
      ...(d.binding ? {"Application":d.binding.application,"Service ID":d.binding.serviceId,"Remote operation":d.binding.operation,
        "Contract version":d.binding.version,"Binding revision":d.binding.revision,"Attempt ID":d.binding.attempt} : {}),
      "Receipt key":d.receipt?.key,"Receipt time":time(d.receipt?.at),"Attendance effects":m?.effects,
      "Employee notices":m?.notices,"Day recomputations":m?.day.recomputations,"Receipt checks":d.checks,
      "Expected outcome":m?.expected,"Observed outcome":m?.status})),
      panel("Causal chain",table(["Event","Cause","Time"],d.history.map(x=>[x.event,h("code",null,x.cause),time(x.at)]))));
    return div("",head,div("split",panel("Presence confirmation",pairs({
      Movement:words(d.kind),Office:d.organization,"Original manager":d.manager||"No manager",Workflow:"v"+d.version,
      "Request revision":d.revision,"Movement revision":d.ownerRevision,Attempts:d.attempts,"Next check":time(d.retryAt),
      Deadline:time(d.deadline),"Reminder cycle":d.cycle,Late:d.late?"Yes":"No",Reviewer:d.mode})),
      panel("Reviewer action",d.canAct?div("stack",
        label("Reason for rejection",h("textarea",{value:reason,maxLength:300,placeholder:"Required to reject",onChange:e=>setReason(e.target.value)})),
        div("tools",button("Approve",()=>act("approve"),"primary",busy),button("Reject",()=>act("reject"),"danger",busy||!reason.trim()))):
        d.canRetry?button("Check receipt & retry",()=>send("requests/"+d.id+"/retry"),"primary",busy):
        h("p",null,d.closed?"Attendance confirmed the decision.":"No action available for this role or operation."),
        m&&pairs({"Attendance state":m.status,"Counted today":m.day.counted,...(m.indicator?{Indicator:m.indicator}:{})}),
        button("Inspect trace →",()=>go(5),"link"))),history(d));
  }
  function simulator(){
    if(!sim)return panel("Loading simulation…");
    const b=sim.batch,f=sim.faults,live=b&&["Running","Paused"].includes(b.state);
    const change=(k,v)=>configure({...batch,[k]:v});
    const numeric=(k,name,min,max)=>label(name,h("input",{type:"number",value:batch[k],min,max,onChange:e=>change(k,+e.target.value)}));
    const action=(text,cmd,disabled=false)=>button(text,()=>send("simulation/"+cmd),"",disabled||busy);
    return div("",panel("Generate movements",
      div("fields",label("Batch size",select(batch.limit,[1,10,100,1000,0].map(x=>[x,x||"Continuous ∞"]),v=>change("limit",+v),"Batch size")),
        label("Reviewers",select(batch.mode,["manual","automatic","mixed"].map(x=>[x,x]),v=>change("mode",v),"Reviewers")),
        label("Release",select(batch.version,[[1,"Standard"],[2,"Extended"]],v=>change("version",+v),"Release")),
        numeric("seed","Seed",0,999999),numeric("rate","Cases / second",1,100),numeric("cap","Pending limit",1,2000),
        numeric("delay","Review delay (ms)",0,60000)),
      div("tools",label("Scenario",select(Object.keys(batch.weights).length===1?Object.keys(batch.weights)[0]:"random",
        [["random","Random mix"],...sim.cases.map(x=>[x,x])],v=>change("weights",v==="random"?defaults.weights:{[v]:1}),"Scenario")),
        button("Start batch",()=>send("simulation",batch),"primary",busy||live||!Object.keys(batch.weights).length),
        action(b?.state==="Paused"?"Resume":"Pause",b?.state==="Paused"?"resume":"pause",!live),action("Stop","stop",!live)),
      h("details",null,h("summary",null,"Edit scenario weights"),div("weights",...sim.cases.map(x=>label(x,
        h("input",{type:"number",min:0,max:1000,value:batch.weights[x]||0,onChange:e=>{
          const w={...batch.weights};if(+e.target.value>0)w[x]=+e.target.value;else delete w[x];change("weights",w);
        }}))))),
      h("p",null,"Extended review reminds every "+sim.interval/1000+"s and escalates after "+sim.deadline/1000+"s. Zero weight excludes a case.")),
      panel("Fault controls",div("tools",
        action(f.unavailable?"Restore Attendance":"Take Attendance offline",f.unavailable?"online":"offline"),
        action(sim.pausedIntake?"Resume intake":"Pause intake",sim.pausedIntake?"resume-intake":"pause-intake"),
        action(f.hold?"Release outbox":"Hold outbox",f.hold?"release":"hold"),
        action(f.failSend?"Restore sends":"Fail sends",f.failSend?"restore-send":"break-send"),
        action("Retry failed sends ("+sim.failed+")","republish",!sim.failed))),
      panel("Latest run",pairs({State:b?.state,Generated:b?.generated,Pending:sim.pending,"All movements":sim.total,
        Passed:sim.rows.filter(x=>x.verdict==="Passed").length,Failed:sim.rows.filter(x=>x.verdict==="Failed").length}),
        table(["Case","Dispatch","Expected","Attendance","Inbox","Verdict"],sim.rows.slice(0,100).map(r=>[
          r.request?link(r.id,r.employee,5):r.employee,r.dispatch?.status||"—",r.expected,pill(r.status),words(r.request),pill(r.verdict)]))));
  }
  function page(){
    if(view===0)return inbox();
    if(view===3)return panel("Local deliveries",table(["Request","Recipient","Cycle","Attempts","Status","Scheduled"],
      notes.map(n=>[link(n.requestId,n.employee),n.recipient,n.cycle||"Assigned",n.attempts,pill(n.status),time(n.next)])));
    if(view===4)return simulator();
    if(view===6){
      if(!metrics)return panel("Loading measurements…");
      const m=metrics,t=m.timings;
      return div("",panel("Observed latency · milliseconds",
        table(["Stage","Samples","p50","p95","p99"],t.stages.map(x=>[x.stage,x.count,...[x.p50,x.p95,x.p99].map(v=>v.toFixed(4))])),
        h("p",null,"Latest 10,000 observations per stage since Inbox started. End to end includes reviewer wait.")),
        panel("Inbox process and recorded outcomes",pairs({"Memory (MiB)":(t.workingSet64/1048576).toFixed(1),
          "CPU seconds":t.cpuSeconds.toFixed(2),Duplicates:m.duplicates,Conflicts:m.conflicts,Failures:m.failures,Retries:m.retries})));
    }
    return request();
  }
  return div("layout",h("aside",null,div("brand",div("logo",icon(0)),"Presence"),
    h("small",null,"Attendance review"),h("nav",null,...names.map((n,i)=>!operator&&[4,6].includes(i)?null:
      button(h(React.Fragment,null,icon(i),n),()=>{go(i);setError("")},view===i?"active":""))),
    div("local",h("small",null,"LOCAL DEMO"),h("p",null,"Synthetic data only"))),
    h("main",null,h("header",null,div("breadcrumb","Attendance review  /  "+names[view]),
      div("tools",h("small",null,timeStamp?"● Live · "+time(timeStamp):"Connecting"),
        select(actor,actors.map(x=>[x.id,x.id+" · "+x.role+" / "+x.office]),choose,"Switch reviewer"))),
      div("content",div("title",h("h1",null,names[view]),operator&&view===0?button("+ New simulation",()=>go(4),"primary"):null),
        error&&div("error",error,button("Dismiss",()=>setError(""))),page())));
}
ReactDOM.createRoot(document.getElementById("root")).render(h(Board));
