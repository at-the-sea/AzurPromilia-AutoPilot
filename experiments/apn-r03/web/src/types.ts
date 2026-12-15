export type World={x:number,y:number}
export type Point={point:World,radius:number,action:string,layer:number,height?:number,mode:string,clearance?:number}
export type Fence={a:World,b:World,layer:number}
export type Road=Fence&{cost:number}
export type Route={name:string,version:string,map:string,mapVersion:string,points:Point[],fences:Fence[],teleport:boolean,corridors?:Road[]}
export type Segment={index:number,path:World[],layer:number,mode:string,gap?:string,clearance?:number}
export type Profile={version:string,map:{version:string,origin:World,metersPerPixel:number},image?:string,width:number,height:number,features:string[],missing:string[]}
export type Bindings={forward:number,back:number,map:number,return:number,pixelsPerDegree:number,windowKeys:boolean,
    windowClick:boolean,windowTurn:boolean,windowDrag:boolean,windowScroll:boolean}
export type Settings={keys:Bindings,source:string,developer:boolean,catalog?:string,profileId?:string,profileVersion?:string}
export type Snapshot={
  id:number,plugin:string,state:string,result:{status:string,page:string,layer:string,progress:number,position?:World,
    rejoin?:World[],prediction?:World,heading?:number,camera?:number},captureState:string,sourceNote:string,title?:string,channel?:string,
    input?:string,hotkey?:boolean,dpi?:number,width?:number,height?:number,frame?:number,ageMs?:number
}
export type Candidate={handle:number,title:string,pid:number,executable:string}
export type Pack={id:string,version:string,author:string,kind:string}
export type Installed={info:Pack,source:string,active:boolean,valid:boolean,subscribed?:boolean}
export type Entry={key:string,progress:number,event:string,at:string,point?:World}
export type Saved={key:string,name:string}
export type Events={
    config:Settings,profile:Profile,snapshot:Snapshot,windows:Candidate[],routes:Saved[],route:Route,
    preview:{key:string,segments:Segment[]},installed:Installed[],catalog:Pack[],history:Entry[],log:string[],
    frozen:string,error:string,notice:string
}
export type Incoming={[K in keyof Events]:{type:K,value:Events[K]}}[keyof Events]
declare global {
    interface Window {chrome?:{webview?:{postMessage:(v:unknown)=>void,
        addEventListener:(type:'message',cb:(event:MessageEvent<Incoming>)=>void)=>void}}}
}
export const bridge=window.chrome?.webview
export function send(cmd:string,args?:unknown){bridge?.postMessage({cmd,args})}
export const rounded=(n:number)=>Math.round(n*100)/100
export const label=(p:World)=>rounded(p.x)+' , '+rounded(p.y)
export const empty=(mapVersion='local'):Route=>({name:'新芽山谷路线',version:'1.0',map:'sprout',mapVersion,points:[],fences:[],teleport:false})
