import React,{useEffect,useState} from 'react'
import {createRoot} from 'react-dom/client'
import {bridge,send,label,empty,type Incoming,type Events,type Settings,type Profile,type Snapshot,type Candidate,type Route,type Saved} from './types'
import Field from './Map'
import './style.css'

const pages=['地图与任务','画面标定','创意工坊','运行记录','设置与诊断']
const icons=['M3 6l6-3 6 3 6-3v15l-6 3-6-3-6 3z M9 3v15 M15 6v15','M9 3H3v6 M15 3h6v6 M3 15v6h6 M21 15v6h-6 M8 12h8 M12 8v8','M3 9l9-5 9 5-9 5z M3 13l9 5 9-5 M3 17l9 5 9-5','M3 6h18 M3 12h18 M3 18h11','M3 6h4m4 0h10M3 17h11m4 0h3M7 4v4h4V4zM14 15v4h4v-4z']
class Boundary extends React.Component<{children:React.ReactNode},{error:boolean}>{
    state={error:false}
    static getDerivedStateFromError(){return {error:true}}
    render(){return this.state.error?<p>页面载入失败。顶部暂停和停止仍然可用。</p>:this.props.children}
}

function Run({state,route,change,saved,windows}:{state?:Snapshot,route:Route,change:(r:Route)=>void,saved:Saved[],windows:Candidate[]}){
    const [kind,setKind]=useState('patrol')
    const [category,setCategory]=useState('daily')
    const [resume,setResume]=useState(true)
    const [chosen,setChosen]=useState('')
    return <aside>
        <div className="row"><h2>{state?.state??'连接中'}</h2><small className="push">{state?.plugin}</small></div>
        <p className="status">{state?.result.status}</p>
        <dl>
            <dt>采集</dt><dd>{state?.captureState} {state?.channel}</dd>
            <dt>最近画面</dt><dd>{state?.frame?'#'+state.frame+' · '+state.ageMs+' ms':'无'}</dd>
            <dt>页面 / 浮层</dt><dd>{state?.result.page||'未识别'} {state?.result.layer}</dd>
            <dt>位置</dt><dd>{state?.result.position?label(state.result.position)+' m':'未定位'}</dd>
            <dt>已处理航点</dt><dd>{state?.result.progress??0}</dd>
        </dl>
        <div className="row"><b>游戏窗口</b><button className="push link" onClick={()=>send('detect')}>刷新</button></div>
        <select value={windows.find(w=>w.title===state?.title)?.handle??0} onChange={e=>send('bind',+e.target.value)}>
            <option value="0">未绑定</option>
            {windows.map(w=><option key={w.handle} value={w.handle}>{w.title} · {w.pid}</option>)}
        </select>
        <hr/>
        <label>任务<select value={kind} onChange={e=>setKind(e.target.value)}><option value="patrol">新芽巡航</option><option value="daily">日常奖励</option><option value="both">日常后巡航</option></select></label>
        {kind!=='patrol'&&<label>奖励类别<select value={category} onChange={e=>setCategory(e.target.value)}><option value="daily">日常</option><option value="mail">邮件</option></select></label>}
        {kind!=='daily'&&<>
            <label>个人线路<select value={chosen} onChange={e=>{setChosen(e.target.value);if(e.target.value) send('load',e.target.value)}}>
                <option value="">选择已保存副本</option>
                {saved.map(s=><option key={s.key} value={s.key}>{s.name} · {s.key.slice(0,5)}</option>)}
            </select></label>
            <div className="row"><input value={route.name} onChange={e=>change({...route,name:e.target.value})}/><input className="tiny" value={route.version} onChange={e=>change({...route,version:e.target.value})}/></div>
            <div className="row">
                <button onClick={()=>change(empty(route.mapVersion))}>新建</button>
                <button onClick={()=>send('importRoute')}>导入</button>
                <button disabled={!chosen} onClick={()=>send('exportRoute',chosen)}>导出</button>
                <button onClick={()=>send('save',route)}>另存</button>
            </div>
            <label><input type="checkbox" checked={resume} onChange={e=>setResume(e.target.checked)}/>从同版本断点继续</label>
            <label><input type="checkbox" checked={route.teleport} onChange={e=>change({...route,teleport:e.target.checked})}/>尝试免费传送</label>
        </>}
        <button className="primary start" onClick={()=>send('start',{route,category,kind,resume})}>启动任务</button>
        <small>前台模式启动后切回游戏。替换任务前将取消当前任务并释放持键。</small>
    </aside>
}

function Calibration({profile,frozen,config}:{profile?:Profile,frozen?:string,config?:Settings}){
    const [id,setId]=useState('hud')
    const [version,setVersion]=useState(profile?.map.version??'local')
    const [scale,setScale]=useState(profile?.map.metersPerPixel??1)
    const [a,setA]=useState([0,0])
    const [b,setB]=useState([0,0])
    function at(e:React.PointerEvent){
        const r=e.currentTarget.getBoundingClientRect()
        return [(e.clientX-r.left)/r.width,(e.clientY-r.top)/r.height].map(n=>Math.max(0,Math.min(1,n)))
    }
    const area={x:Math.min(a[0],b[0]),y:Math.min(a[1],b[1]),width:Math.abs(b[0]-a[0]),height:Math.abs(b[1]-a[1])}
    const keys=['hud','menu','zone','bigMap','detail','daily','loading','risk','popup','settlement','combat','reconnect',
        'openMap','openDaily','dailyShortcut','mapIcon','worldMap','sprout','acceptReward','reconnectFree','close','safeBlank','player',
        'center','heading','camera','miniCenter','miniMap','bigRegion','teleportFree','dailyClaim','dailyClaimed','dailyDisabled',
        'mailClaim','mailClaimed','mailDisabled','interactFree','interactionDone']
    if(config?.profileId)return <div className="page"><h2>正在使用工坊资源</h2><button onClick={()=>send('local')}>切回个人标定</button></div>
    return <div className="page">
        <h2>新芽山谷底图</h2><p>使用你有权使用的北向地图。原点在左上，向东为 X 正向，向北为 Y 正向。</p>
        <div className="row">
            <label>版本<input value={version} onChange={e=>setVersion(e.target.value)}/></label>
            <label>米 / 像素<input type="number" min=".001" step=".01" value={scale} onChange={e=>setScale(+e.target.value)}/></label>
            <button onClick={()=>send('map',{version,scale})}>导入 PNG</button>
        </div>
        <hr/><h2>本地识别模板</h2>
        <p>先绑定游戏窗口，再截取当前帧。拖选稳定且唯一的特征，再保存模板。miniMap 和 bigRegion 仅记录区域。保存后重启任务生效。</p>
        <div className="row">
            <button onClick={()=>send('freeze')}>截取当前帧</button>
            <select value={id} onChange={e=>setId(e.target.value)}>{keys.map(k=><option key={k}>{k}</option>)}</select>
            <button className="primary" disabled={!frozen || !area.width || !area.height} onClick={()=>send('template',{id,area})}>保存选区</button>
        </div>
        {frozen&&<div className="crop" onPointerDown={e=>{e.currentTarget.setPointerCapture(e.pointerId);setA(at(e));setB(at(e))}}
            onPointerMove={e=>{if(e.buttons===1)setB(at(e))}}>
            <img src={frozen} draggable={false}/>
            <div style={{left:area.x*100+'%',top:area.y*100+'%',width:area.width*100+'%',height:area.height*100+'%'}}/>
        </div>}
        <p>已标定：{profile?.features.join(' · ')||'暂无'}</p>
        {!!profile?.missing.length&&<p className="warning">巡航还缺：{profile.missing.join(' · ')}</p>}
    </div>
}

function Workshop({packs,items,config}:{packs:Events['installed'],items:Events['catalog'],config?:Settings}){
    const [url,setUrl]=useState(config?.catalog??'')
    useEffect(()=>send('installed'),[])
    return <div className="page">
        <h2>内容包</h2>
        <p>仅接收静态配置和图像。这里显示下次启动任务使用的标定；运行中的任务不切换资源。路线始终另存个人副本。</p>
        <p>标定来源：{config?.profileId?config.profileId+' · '+config.profileVersion:'个人标定'}</p>
        <div className="row"><button onClick={()=>send('importPackage')}>导入 ZIP</button><button onClick={()=>send('folder')}>从目录导入</button>
            <button onClick={()=>send('local')}>使用个人标定</button></div>
        <h3>本地版本</h3>
        {!packs.length&&<p>暂无已安装内容</p>}
        {packs.map(p=><div className="record" key={p.info.id+p.info.version}>
            <div><b>{p.info.id} · {p.info.version}</b> {p.valid?p.active?'当前版本':'已安装':'校验失败'}<small>{p.source}</small></div>
            <button disabled={!p.valid} onClick={()=>send('switch',p.info)}>{p.info.kind==='route'?'导入路线':'启用标定'}</button>
            <button disabled={!p.valid} onClick={()=>send('exportPackage',p.info)}>导出</button>
            {p.subscribed&&<button onClick={()=>send('disable',p.info)}>取消订阅</button>}
        </div>)}
        <hr/><h2>浏览静态索引</h2>
        <div className="row"><input type="url" placeholder="https://…/index.json" value={url} onChange={e=>setUrl(e.target.value)}/>
            <button onClick={()=>send('catalog',url)}>读取目录</button></div>
        {items.map((p,i)=><div className="record" key={i}><div>{p.id} · {p.version} · {p.author} · {p.kind}</div>
            <button onClick={()=>send('subscribe',i)}>订阅 / 更新</button></div>)}
    </div>
}

function History({entries}:{entries:Events['history']}){
    const [page,setPage]=useState(0)
    const [points,setPoints]=useState(false)
    useEffect(()=>send('history',{page,points}),[page,points])
    return <div className="page">
        <div className="row"><h2>任务历史</h2>
            <label><input type="checkbox" checked={points} onChange={()=>{setPoints(!points);setPage(0)}}/>仅带坐标记录</label>
            <button className="push" onClick={()=>send('history',{page,points})}>刷新</button>
            <button disabled={!page} onClick={()=>setPage(page-1)}>上一页</button><span>{page+1}</span><button disabled={entries.length<50} onClick={()=>setPage(page+1)}>下一页</button>
        </div>
        {entries.map((e,i)=><div className="record" key={i}><span>{new Date(e.at).toLocaleString()}</span>
            <b>{e.event}</b><span>{e.key.split(':')[0]} · {e.progress}</span><span>{e.point&&label(e.point)}</span></div>)}
        {!entries.length&&<p>暂无记录。</p>}
    </div>
}

function SettingsPage({config,state,log}:{config:Settings,state?:Snapshot,log:string[]}){
    const [c,set]=useState(config)
    const [thumb,picture]=useState(false)
    useEffect(()=>send('log'),[])
    return <div className="page">
        <h2>采集与输入</h2><p>选择首选采集通道。勾选的动作使用窗口消息，其余使用前台输入。修改输入或采集模式会终止当前任务。</p>
        <div className="grid">
            <label>采集首选<select value={c.source} onChange={e=>set({...c,source:e.target.value})}>
                {['wgc','dxgi','print','gdi'].map(k=><option key={k} value={k}>{k.toUpperCase()}</option>)}
            </select></label>
            {([['forward','前进 VK'],['back','后退 VK'],['map','地图 VK'],['return','返回 VK'],['pixelsPerDegree','像素 / 度']] as const)
                .map(([k,n])=><label key={k}>{n}<input value={c.keys[k]} type="number" onChange={e=>set({...c,keys:{...c.keys,[k]:+e.target.value}})}/></label>)}
        </div>
        <div className="row">
            {([['windowKeys','键盘'],['windowClick','点击'],['windowDrag','拖动'],['windowTurn','转向'],['windowScroll','滚轮']] as const)
                .map(([k,t])=><label key={k}><input type="checkbox" checked={c.keys[k]} onChange={()=>set({...c,keys:{...c.keys,[k]:!c.keys[k]}})}/>{t}</label>)}
        </div>
        <div className="row"><label><input type="checkbox" checked={c.developer} onChange={()=>set({...c,developer:!c.developer})}/>开发者工具</label>
            <button className="primary" onClick={()=>send('settings',c)}>应用设置</button></div>
        <hr/><h2>诊断摘要</h2>
        <p>{state?.captureState} · {state?.width??0} × {state?.height??0} · DPI {state?.dpi??'未知'} · {state?.input||'无派发记录'}</p>
        <p>{state?.sourceNote}</p>
        <div className="row"><button onClick={()=>send('diagnostics',thumb)}>导出 ZIP</button><label><input type="checkbox" checked={thumb} onChange={()=>picture(!thumb)}/>包含当前画面缩略图</label>
            <button className="push" onClick={()=>send('log')}>刷新记录</button></div>
        <pre>{log.join('\n')}</pre>
    </div>
}

function App(){
    const [data,setData]=useState<Partial<Events>>({})
    const [route,change]=useState<Route>(empty())
    const [page,show]=useState(0)
    const [compact,collapse]=useState(false)
    const [dark,theme]=useState(false)
    const [info,notify]=useState('')
    useEffect(()=>{
        let toast=0
        bridge?.addEventListener('message',(e:MessageEvent<Incoming>)=>{
            const {type,value}=e.data
            if(type==='route'){change(value);return}
            if(type==='error'||type==='notice'){
                notify(value);clearTimeout(toast);toast=window.setTimeout(()=>notify(''),5000);return
            }
            if(type==='profile')change(r=>r.points.length?r:{...r,mapVersion:value.map.version})
            setData(old=>({...old,[type]:value}))
        })
        send('ready')
    },[])
    useEffect(()=>{
        if(data.profile && data.config && data.snapshot && document.querySelector('.leaflet-container')) send('rendered')
    },[!!data.profile,!!data.config,!!data.snapshot])
    useEffect(()=>{
        if(page!==1){send('unfreeze');setData(d=>({...d,frozen:undefined}))}
    },[page])
    useEffect(()=>{
        if(!route.points.length){setData(d=>({...d,preview:undefined}));return}
        const t=setTimeout(()=>send('preview',route),180)
        return ()=>clearTimeout(t)
    },[route,data.profile])
    return <div className={'app '+(compact?'compact ':'')+(dark?'dark':'')}>
        <nav>
            <button onClick={()=>collapse(!compact)} title="折叠导航"><strong>{compact?'›':'APN　‹'}</strong></button>
            {pages.map((title,i)=><button key={i} className={page===i?'selected':''} onClick={()=>show(i)} title={title}>
                <svg viewBox="0 0 24 24"><path d={icons[i]}/></svg>{!compact&&title}</button>)}
            <button onClick={()=>theme(!dark)}>{dark?'浅色':'深色'}</button>
        </nav>
        <main>
            {!bridge&&<p className="warning">当前为浏览器预览。请使用 APN.exe 连接本地引擎。</p>}
            {info&&<div className="toast" role="status">{info}</div>}
            <section hidden={page!==0}>
                <Boundary><Field visible={page===0} profile={data.profile} route={route} change={change}
                    segments={data.preview?.segments??[]} state={data.snapshot}/></Boundary>
                <Run state={data.snapshot} saved={data.routes??[]} windows={data.windows??[]} route={route} change={change}/>
            </section>
            <Boundary key={page}>
                {page===1&&<Calibration profile={data.profile} config={data.config} frozen={data.frozen}/>}
                {page===2&&<Workshop packs={data.installed??[]} items={data.catalog??[]} config={data.config}/>}
                {page===3&&<History entries={data.history??[]}/>}
                {page===4&&data.config&&<SettingsPage config={data.config} state={data.snapshot} log={data.log??[]}/>}
            </Boundary>
        </main>
    </div>
}
createRoot(document.getElementById('root')!).render(<App/>)
