import {useEffect,useRef,useState} from 'react'
import L from 'leaflet'
import 'leaflet/dist/leaflet.css'
import {type World,type Route,type Profile,type Point,type Segment,type Snapshot,rounded,label} from './types'

type Props={profile?:Profile,route:Route,change:(r:Route)=>void,segments:Segment[],state?:Snapshot,visible:boolean}
const lat=(p:World):L.LatLngTuple=>[p.y,p.x]
function line(group:L.LayerGroup,points:World[],color:string,dashArray?:string){
    if(points.length>1) L.polyline(points.map(lat),{color,weight:3,dashArray,interactive:false}).addTo(group)
}
function place(point:L.LatLng){return {x:rounded(point.lng),y:rounded(point.lat)}}
export default function Field({profile,route,change,segments,state,visible}:Props){
    const host=useRef<HTMLDivElement>(null)
    const [map,setMap]=useState<L.Map>()
    const [mode,setMode]=useState('point')
    const [first,setFirst]=useState<World>()
    const [position,setPosition]=useState<World>()
    const [layer,setLayer]=useState(0)
    const [tracks,setTracks]=useState({plan:true,actual:true,prediction:true,join:true})
    const [active,setActive]=useState(0)
    const history=useRef<{id:number;data:World[]}>({id:0,data:[]})
    const target=route.points[active]
    useEffect(()=>{if(active>=route.points.length)setActive(0)},[route.points.length,active])
    const gap=segments.filter(s=>s.gap)
    function update(p:Partial<Point>,n=active){
        change({...route,points:route.points.map((q,i)=>i===n?{...q,...p}:q)})
    }
    useEffect(()=>{
        const m=L.map(host.current!,{crs:L.CRS.Simple,minZoom:-7,maxZoom:5,preferCanvas:true,
            attributionControl:false,zoomControl:false}).setView([-100,100],1)
        L.control.zoom({position:'bottomleft'}).addTo(m)
        setMap(m)
        const resize=new ResizeObserver(()=>m.invalidateSize({animate:false}))
        resize.observe(host.current!)
        return ()=>{resize.disconnect();m.remove()}
    },[])
    useEffect(()=>{
        if(!map||!profile?.image)return
        const {origin,metersPerPixel:k}=profile.map
        const area=L.latLngBounds([origin.y-profile.height*k,origin.x],[origin.y,origin.x+profile.width*k])
        const overlay=L.imageOverlay(profile.image,area).addTo(map)
        map.fitBounds(area)
        return ()=>{overlay.remove()}
    },[map,profile])
    useEffect(()=>{
        if(!map||!visible)return
        function click(e:L.LeafletMouseEvent){
            const p=place(e.latlng)
            if(mode==='point'){
                setActive(route.points.length)
                change({...route,points:[...route.points,{point:p,radius:3,action:'stop',layer,mode:'ground'}]})
            }else if(mode==='fence'||mode==='road'){
                if(first){
                    if(first.x===p.x && first.y===p.y)return
                    if(mode==='road') change({...route,corridors:[...(route.corridors??[]),{a:first,b:p,layer,cost:1}]})
                    else change({...route,fences:[...route.fences,{a:first,b:p,layer}]})
                    setFirst(undefined)
                }else setFirst(p)
            }
        }
        function move(e:L.LeafletMouseEvent){setPosition(place(e.latlng))}
        map.on('click',click).on('mousemove',move)
        return ()=>{map.off('click',click).off('mousemove',move)}
    },[map,visible,route,change,mode,first,layer])
    useEffect(()=>{
        if(!map||!visible)return
        const group=L.layerGroup().addTo(map)
        if(tracks.plan)segments.filter(s=>s.layer===layer).forEach(s=>{
            line(group,s.path,'#168466')
            if(s.gap && s.index && route.points[s.index])line(group,[route.points[s.index-1].point,route.points[s.index].point],'#b54d37','6 8')
        })
        route.points.forEach((p,i)=>{
            if(p.layer!==layer)return
            const marker=L.circleMarker(lat(p.point),{radius:active===i?10:7,fillOpacity:1,color:'#fff',weight:2,
                fillColor:active===i?'#153a2b':'#168466',bubblingMouseEvents:false}).addTo(group)
            marker.on('click',()=>setActive(i))
            marker.bindTooltip(String(i+1),{permanent:route.points.length<45,direction:'top',offset:[0,-7]})
        })
        route.fences.filter(f=>f.layer===layer).forEach(f=>line(group,[f.a,f.b],'#ba482f'))
        route.corridors?.filter(f=>f.layer===layer).forEach(f=>line(group,[f.a,f.b],'#5c7d71','4 4'))
        if(first) L.circleMarker(lat(first),{color:'#ba482f',radius:5}).addTo(group)
        return ()=>{group.remove()}
    },[map,route,segments,active,tracks,visible,first,layer])
    useEffect(()=>{
        if(!map||!visible||!state)return
        const group=L.layerGroup().addTo(map)
        if(history.current.id!==state.id)history.current={id:state.id,data:[]}
        const data=history.current.data
        const {position:p,rejoin}=state.result
        if(tracks.prediction && p && state.result.prediction)line(group,[p,state.result.prediction],'#636a71','2 5')
        if(tracks.join && rejoin)line(group,rejoin,'#b67818','4 6')
        if(p && label(p)!==label(data.at(-1)??{x:NaN,y:NaN})){
            data.push(p)
            if(data.length>1200)data.shift()
        }
        if(tracks.actual){
            line(group,data,'#2e65b2')
            if(p)L.circleMarker(lat(p),{radius:6,fillColor:'#2e65b2',fillOpacity:1,color:'#fff'}).addTo(group)
        }
        return ()=>{group.remove()}
    },[map,state,visible,tracks])
    const coord=(key:'x'|'y')=><label>{key.toUpperCase()} (m)<input type="number" value={target.point[key]}
        onChange={e=>update({point:{...target.point,[key]:+e.target.value}})}/></label>
    return <div className="map-page">
        <div className="toolbar">
            {Object.entries({point:'添加航点',road:'确认走廊',fence:'画围栏',pan:'查看'}).map(([key,name])=>
                <button key={key} className={key===mode?'selected':''} onClick={()=>{setMode(key);setFirst(undefined)}}>{name}</button>)}
            <button onClick={()=>route.points.length&&map?.fitBounds(L.latLngBounds(route.points.map(p=>lat(p.point))),{padding:[32,32],maxZoom:3})}>全线</button>
            <label>层 <input className="tiny" type="number" value={layer} onChange={e=>setLayer(Math.trunc(+e.target.value))}/></label>
            <span className="push">{profile?.map.version??'local'} · {position?label(position)+' m':'新芽山谷'}</span>
        </div>
        <div className="field">
            <div className="canvas" ref={host}/>
            {!profile?.image && !route.points.length && <div className="empty-map">
                <strong>新芽山谷</strong><p>当前为米制坐标网格，尚未加载底图。<br/>在「画面标定」导入地图，或直接点选航点。</p>
            </div>}
            <div className="legend">
                {([['plan','规划'],['actual','实测'],['prediction','预测'],['join','接回']] as const).map(([k,t])=>
                    <label key={k}><input type="checkbox" checked={tracks[k]} onChange={()=>setTracks({...tracks,[k]:!tracks[k]})}/>{t}</label>)}
            </div>
        </div>
        {first&&<small>已选择起点，再点一次设置终点。</small>}
        <div className="editor">
            <div className="row"><b>线路编辑</b><small>{route.points.length} 个点 · {route.fences.length} 条围栏 · {route.corridors?.length??0} 段走廊</small>
                {gap.length>0&&<span className="warning">第 {gap.map(s=>s.index+1).join('、')} 点缺少连接</span>}
                {!!route.corridors?.length&&<button onClick={()=>change({...route,corridors:route.corridors!.slice(0,-1)})}>撤销走廊</button>}
                {!!route.fences.length&&<button className="push" onClick={()=>change({...route,fences:route.fences.slice(0,-1)})}>撤销围栏</button>}
            </div>
            {route.points.length>0?<div className="grid">
                <label>航点<select value={active} onChange={e=>setActive(+e.target.value)}>
                    {route.points.map((_,i)=><option value={i} key={i}>#{i+1}</option>)}</select></label>
                {target&&<>{coord('x')}{coord('y')}
                    <label>半径 (m)<input type="number" value={target.radius} min=".1" step=".5" onChange={e=>update({radius:+e.target.value})}/></label>
                    <label>动作<select value={target.action} onChange={e=>update({action:e.target.value})}>
                        {Object.entries({stop:'停靠',pass:'通过',interact:'交互',takeoff:'起飞 · 预留',land:'降落 · 预留'}).map(([k,s])=><option key={k} value={k}>{s}</option>)}
                    </select></label>
                    <label>方式<select value={target.mode} onChange={e=>update({mode:e.target.value})}><option value="ground">地面</option><option value="air">空中 · 预留</option></select></label>
                    <button onClick={()=>{change({...route,points:route.points.filter((_,i)=>i!==active)});setActive(Math.max(0,active-1))}}>删除</button>
                </>}
            </div>:<small>选择「添加航点」后在地图上点击。左键拖动平移，滚轮缩放。</small>}
        </div>
    </div>
}
