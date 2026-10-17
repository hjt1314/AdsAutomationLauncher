"use client";
import { useCallback, useEffect, useRef, useState, type ComponentType, type ReactNode } from "react";
import { ArrowDown, ArrowUp, Check, Database, FileCode2, FolderOpen, GitBranch, LoaderCircle, RefreshCw, ShieldCheck, Trash2, TriangleAlert, Upload } from "lucide-react";

type Request = <T>(url: string, options?: RequestInit) => Promise<T>;
type SqlFile = { name: string; contentBase64: string };
type Service = { id: string; name: string; hostLabel: string; repository: string };
type Catalog = { repository: string; branch: "main"; commitSha: string; files: { path: string; bytes: number }[] };
type View = { plan: { id: string; serviceName: string; createdAt: string; source: { kind: string; repository: string; branch: string; commitSha: string }; files: { name: string; bytes: number; sha256: string }[] }; result: { state: string; message: string; target: { server: string; database: string; backupDirectory: string } | null; files: { name: string; state: string; message: string }[] } | null; attempts: { id: string; action: string; status: string; message: string }[]; busy: boolean };
type Modal = ComponentType<{ title: string; close: () => void; children: ReactNode }>;
const label = (v: string) => ({ preparing: "正在预检", ready: "预检通过", executing: "正在执行", succeeded: "执行成功", failed: "失败", pending: "结果待确认", queued: "排队中", running: "执行中", NotStarted: "尚未执行", Running: "执行中", Succeeded: "成功", Failed: "失败", Pending: "待确认", Skipped: "已停止" }[v] ?? v);
const errorMessage = (e: unknown) => e instanceof Error ? e.message : "任务请求未确认，请查询原任务。";
function decode(content: string) { return new TextDecoder("utf-8", { fatal: true }).decode(Uint8Array.from(atob(content), c => c.charCodeAt(0))); }
function encode(bytes: Uint8Array) { let value = ""; for (let i = 0; i < bytes.length; i += 16384) value += String.fromCharCode(...bytes.subarray(i, i + 16384)); return btoa(value); }

export function ManualSqlPanel({ request, groupId, online, capable, blocked = "", Modal, initialJobId = "" }: { request: Request; groupId: string; online: boolean; capable: boolean; blocked?: string; Modal: Modal; initialJobId?: string }) {
  const [services, setServices] = useState<Service[]>([]), [serviceId, setServiceId] = useState(""), [revision, setRevision] = useState("");
  const [mode, setMode] = useState<"upload" | "git">("upload"), [files, setFiles] = useState<SqlFile[]>([]);
  const [catalog, setCatalog] = useState<Catalog | null>(null), [paths, setPaths] = useState<string[]>([]);
  const [view, setView] = useState<View | null>(null), [history, setHistory] = useState<View[]>([]), [busy, setBusy] = useState(false), [error, setError] = useState("");
  const [confirm, setConfirm] = useState<{ id: string; requestId: string } | null>(null), [acknowledged, setAcknowledged] = useState(false);
  const gate = useRef(false), generation = useRef(0), preflightId = useRef("");
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => { const timer = window.setInterval(() => setNow(Date.now()), 1000);return () => window.clearInterval(timer); }, []);
  const service = services.find(s => s.id === serviceId), enabled = online && capable && !blocked && !busy && !view?.busy;
  const post = useCallback(<T,>(body: unknown) => request<T>("/api/manual-sql", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) }), [request]);
  useEffect(() => {
    const token = ++generation.current; let disposed = false;
    if (groupId === "all") {
      if (initialJobId) void request<{ view: View }>("/api/manual-sql?jobId=" + encodeURIComponent(initialJobId)).then(r => { if (!disposed) setView(r.view); }).catch(e => { if (!disposed) setError(errorMessage(e)); });
      return () => { disposed = true; generation.current = token + 1; };
    }
    void request<{ services: Service[]; revision: string; history: View[] }>("/api/manual-sql?groupId=" + encodeURIComponent(groupId)).then(data => {
      if (disposed || generation.current !== token) return;
      setServices(data.services); setServiceId(data.services[0]?.id ?? "");setRevision(data.revision);setHistory(data.history);
      if (initialJobId) void request<{ view: View }>("/api/manual-sql?jobId=" + encodeURIComponent(initialJobId)).then(r => { if (!disposed && generation.current === token) setView(r.view); }).catch(e => { if (!disposed) setError(errorMessage(e)); });
    }).catch(e => { if (!disposed) setError(errorMessage(e)); });
    return () => { disposed = true; generation.current = token + 1; };
  }, [request, groupId, initialJobId]);
  const refresh = useCallback(async () => {
    const id = view?.plan.id || preflightId.current; if (!id) return;
    const token = generation.current;
    try { const data = await request<{ view: View }>("/api/manual-sql?planId=" + id); if (token === generation.current) setView(current => !current || current.plan.id === id ? data.view : current); }
    catch (e) { if (token === generation.current) setError(errorMessage(e)); }
  }, [request, view?.plan.id]);
  useEffect(() => { if (!view?.busy) return; const timer = window.setInterval(() => void refresh(), 3000);return () => window.clearInterval(timer); }, [view?.busy, refresh]);
  function edit() { generation.current++; preflightId.current = ""; setView(null);setConfirm(null);setAcknowledged(false);setError(""); }
  function changeService(value: string) { edit();setServiceId(value);setFiles([]);setCatalog(null);setPaths([]); }
  async function localFiles(selected: FileList | null) {
    if (!selected || gate.current) return; edit();const token = generation.current;gate.current = true;setBusy(true);
    try {
      const entries = Array.from(selected);if (entries.length > 20 || entries.some(f => !f.name.toLowerCase().endsWith(".sql") || f.size < 1 || f.size > 1024 * 1024) || entries.reduce((n, f) => n + f.size, 0) > 4 * 1024 * 1024 || new Set(entries.map(f => f.name.toLowerCase())).size !== entries.length) throw new Error("请选择 1–20 个不重名的 SQL；每个最大 1 MiB，总量最大 4 MiB。");
      const loaded = await Promise.all(entries.map(async f => { const bytes = new Uint8Array(await f.arrayBuffer());new TextDecoder("utf-8", { fatal: true }).decode(bytes);return { name: f.name, contentBase64: encode(bytes) }; }));
      if (generation.current === token) setFiles(loaded);
    } catch (e) { if (generation.current === token) setError(errorMessage(e)); }
    finally { gate.current = false;setBusy(false); }
  }
  async function readCatalog() {
    if (!service?.repository || gate.current) return;edit();const token = generation.current;gate.current = true;setBusy(true);setFiles([]);setPaths([]);
    try { const data = await request<Catalog>("/api/manual-sql?view=catalog&groupId=" + encodeURIComponent(groupId) + "&serviceId=" + encodeURIComponent(serviceId) + "&repository=" + encodeURIComponent(service.repository));if (generation.current === token) setCatalog(data); }
    catch (e) { if (generation.current === token) setError(errorMessage(e)); }
    finally { gate.current = false;setBusy(false); }
  }
  async function loadSelected() {
    if (!catalog || !paths.length || gate.current) return;edit();const token = generation.current;gate.current = true;setBusy(true);
    try { const data = await post<{ files: SqlFile[] }>({ action: "git-files", groupId, serviceId, repository: catalog.repository, commitSha: catalog.commitSha, paths });data.files.forEach(f => decode(f.contentBase64));if (generation.current === token) setFiles(data.files); }
    catch (e) { if (generation.current === token) setError(errorMessage(e)); }
    finally { gate.current = false;setBusy(false); }
  }
  async function preflight() {
    if (!enabled || !files.length || gate.current) return;gate.current = true;setBusy(true);setError("");const token = generation.current;
    const completed = view?.plan.id === preflightId.current && !view.busy && view.result?.state !== "pending" && !view.attempts.some(a => ["queued", "running", "pending"].includes(a.status));
    const id = !completed && preflightId.current || crypto.randomUUID();preflightId.current = id;
    try { const source = mode === "git" && catalog ? { kind: "git", repository: catalog.repository, commitSha: catalog.commitSha, paths: files.map(f => f.name) } : { kind: "upload", files };
      const data = await post<{ view: View }>({ action: "preflight", groupId, serviceId, revision, requestId: id, source });if (generation.current === token) { setView(data.view);setHistory(h => [data.view, ...h.filter(v => v.plan.id !== data.view.plan.id)].slice(0, 20)); }
    } catch (e) { if (generation.current === token) setError(errorMessage(e)); }
    finally { gate.current = false;setBusy(false); }
  }
  async function action(kind: "execute" | "query") {
    if (!view || gate.current || kind === "execute" && (!confirm || !acknowledged || confirm.id !== view.plan.id)) return;
    gate.current = true;setBusy(true);setError("");const token = generation.current;
    try {
      const data = await post<{ view: View }>({ action: kind, planId: view.plan.id, requestId: kind === "execute" ? confirm!.requestId : crypto.randomUUID(), ...(kind === "execute" ? { confirmed: true } : {}) });
      if (generation.current === token) { setView(data.view);setConfirm(null); }
    } catch (e) { if (generation.current === token) setError(errorMessage(e)); }
    finally { gate.current = false;setBusy(false); }
  }
  const canExecute = enabled && view?.result?.state === "ready" && view.result.target?.database === "EDY_DEV" && !view.attempts.some(a => a.action === "sql-execute") && now - Date.parse(view.plan.createdAt) < 15 * 60000;
  if (groupId === "all" && !view) return <section className="panel" style={{ padding: 24 }}><div className="inline-note"><Database size={20}/><div><strong>先选择具体服务分组</strong><p>在上方选择实验环境，再选择用于连接数据库服务器的服务。</p></div></div></section>;
  return <div style={{ display: "grid", gap: 20, minWidth: 0 }}>
    {error && <div className="inline-error" role="alert"><TriangleAlert size={18}/>{error}</div>}
    {!capable && <div className="inline-note"><TriangleAlert size={18}/><p>Agent 尚未支持手动 SQL，请一起更新本次 Web 和 Agent。已有任务记录仍可查看。</p></div>}
    {blocked && <div className="inline-note"><TriangleAlert size={18}/><p>{blocked}；结果待确认时使用下方“查询原任务”。</p></div>}
    <section className="panel" style={{ padding: 24, minWidth: 0 }}>
      <div className="panel-heading" style={{ padding: 0, marginBottom: 20 }}><div><h2><Database size={20}/>独立执行 SQL</h2><p>固定执行到 EDY_DEV；选择文件并核对顺序，预检通过后再确认执行。</p></div><span className="badge neutral">定时备份 · 遇错停止</span></div>
      <label style={{ display: "grid", gap: 8 }}><strong>数据库服务器连接</strong><select aria-label="数据库服务器连接" value={serviceId} disabled={busy || view?.busy} onChange={e => changeService(e.target.value)} style={{ minWidth: 0, width: "100%", padding: 12, border: "1px solid #dbe5ec", borderRadius: 8 }}><option value="">请选择服务连接</option>{services.map(s => <option key={s.id} value={s.id}>{s.name} · {s.hostLabel}</option>)}</select></label>
      {!services.length && <p className="git-hint">此分组还没有已保存凭据和明确连接方案的服务。</p>}
      <div style={{ display: "flex", gap: 8, flexWrap: "wrap", margin: "20px 0" }}><button className={"button " + (mode === "upload" ? "primary" : "")} disabled={busy || view?.busy} onClick={() => { edit();setMode("upload");setFiles([]); }}><Upload size={16}/>本地上传</button><button className={"button " + (mode === "git" ? "primary" : "")} disabled={busy || view?.busy} onClick={() => { edit();setMode("git");setFiles([]); }}><GitBranch size={16}/>从 main 选择</button></div>
      {mode === "upload" ? <label className="file-upload" style={{ minHeight: 100 }}><FolderOpen size={24}/><strong>选择 SQL 文件</strong><span>UTF-8 · 最多 20 个 · 单个 1 MiB · 总量 4 MiB</span><input aria-label="选择 SQL 文件" type="file" accept=".sql" multiple disabled={busy || view?.busy || !serviceId} onChange={e => { void localFiles(e.target.files);e.target.value = ""; }}/></label> : <div>
        <div style={{ display: "flex", gap: 12, alignItems: "center", flexWrap: "wrap" }}><span style={{ overflowWrap: "anywhere" }}>{service?.repository || "此服务尚未关联 Git 仓库"}</span><span className="badge neutral">main</span><button className="button" disabled={!service?.repository || busy || view?.busy} onClick={() => void readCatalog()}><RefreshCw size={15}/>读取 SQL 清单</button></div>
        {catalog && <><p className="git-hint mono">提交 {catalog.commitSha}</p><div style={{ maxHeight: 260, overflow: "auto", margin: "12px 0" }}>{catalog.files.length ? catalog.files.map(f => <label key={f.path} style={{ display: "flex", gap: 10, padding: "8px 0", overflowWrap: "anywhere" }}><input type="checkbox" checked={paths.includes(f.path)} disabled={busy || view?.busy} onChange={e => { edit();setFiles([]);setPaths(p => e.target.checked ? [...p, f.path] : p.filter(v => v !== f.path)); }}/><span>{f.path}</span></label>) : <p>main 中没有 SQL 文件。</p>}</div><button className="button" disabled={!paths.length || paths.length > 20 || busy || view?.busy} onClick={() => void loadSelected()}>读取选中脚本（{paths.length}）</button></>}
      </div>}
      {!!files.length && <div style={{ marginTop: 20 }}><h3>执行顺序（{files.length}）</h3>{files.map((f, index) => <div key={f.name} style={{ padding: "12px 0", borderBottom: "1px solid #e7edf2" }}><div style={{ display: "flex", gap: 8, alignItems: "center", flexWrap: "wrap" }}><span className="badge neutral">{index + 1}</span><strong style={{ flex: "1 1 180px", overflowWrap: "anywhere" }}>{f.name}</strong><button className="button" aria-label={"上移 " + f.name} disabled={!index || busy || view?.busy} onClick={() => { edit();setFiles(p => { const n = [...p];[n[index - 1], n[index]] = [n[index], n[index - 1]];return n; }); }}><ArrowUp size={15}/></button><button className="button" aria-label={"下移 " + f.name} disabled={index === files.length - 1 || busy || view?.busy} onClick={() => { edit();setFiles(p => { const n = [...p];[n[index + 1], n[index]] = [n[index], n[index + 1]];return n; }); }}><ArrowDown size={15}/></button><button className="button" aria-label={"移除 " + f.name} disabled={busy || view?.busy} onClick={() => { edit();setFiles(p => p.filter(v => v.name !== f.name)); }}><Trash2 size={15}/></button></div><details style={{ marginTop: 8 }}><summary>预览 SQL 内容</summary><pre style={{ maxHeight: 240, overflow: "auto", whiteSpace: "pre-wrap", overflowWrap: "anywhere", padding: 12, background: "#f5f8fa" }}>{decode(f.contentBase64).slice(0, 16000)}</pre>{decode(f.contentBase64).length > 16000 && <small>仅展示前 16000 字符，执行以完整文件及其哈希为准。</small>}</details></div>)}</div>}
      <div style={{ display: "flex", gap: 12, marginTop: 20, flexWrap: "wrap" }}><button className="button primary" disabled={!enabled || !serviceId || !files.length} onClick={() => void preflight()}>{busy ? <LoaderCircle className="spin" size={16}/> : <ShieldCheck size={16}/>}上传并预检</button><span className="git-hint">预检不执行所选 SQL；数据库凭据只在服务器读取。重新预检会建立新任务，请核对是否含已执行过的变更。</span></div>
    </section>
    {view && <section className="panel" style={{ padding: 24, minWidth: 0 }}>
      <div className="panel-heading" style={{ padding: 0, marginBottom: 16 }}><div><h2><FileCode2 size={19}/>SQL 执行结果</h2><p style={{ overflowWrap: "anywhere" }}>{view.plan.serviceName} · {view.plan.id}</p></div><span className={"badge " + (view.result?.state === "succeeded" ? "success" : view.result?.state === "failed" ? "error" : "neutral")}>{view.result ? label(view.result.state) : view.attempts[0] ? label(view.attempts[0].status) : "等待预检"}</span></div>
      <p>{view.result?.message || view.attempts[0]?.message || "等待服务器结果。"}</p>
      {view.result?.target && <dl className="git-target"><dt>数据库实例</dt><dd>{view.result.target.server}</dd><dt>目标数据库</dt><dd><strong>{view.result.target.database}</strong></dd><dt>服务器备份目录</dt><dd style={{ overflowWrap: "anywhere" }}>{view.result.target.backupDirectory}</dd></dl>}
      {view.plan.source.kind === "git" && <p className="git-hint" style={{ overflowWrap: "anywhere" }}>{view.plan.source.repository} · main @ {view.plan.source.commitSha}</p>}
      <div className="table-scroll"><table><thead><tr><th>顺序 / SQL 文件</th><th>SHA256</th><th>执行结果</th></tr></thead><tbody>{view.plan.files.map((f, i) => { const r = view.result?.files.find(v => v.name === f.name);return <tr key={f.name}><td style={{ overflowWrap: "anywhere" }}>{i + 1}. {f.name}<small className="table-sub">{f.bytes} 字节</small></td><td><code title={f.sha256}>{f.sha256.slice(0, 16)}…</code></td><td>{r ? label(r.state) : "尚未执行"}<small className="table-sub">{r?.message}</small></td></tr>; })}</tbody></table></div>
      <div style={{ display: "flex", gap: 10, flexWrap: "wrap", marginTop: 20 }}><button className="button primary" disabled={!canExecute} onClick={() => { setAcknowledged(false);setConfirm({ id: view.plan.id, requestId: crypto.randomUUID() }); }}><Database size={16}/>确认并执行 SQL</button><button className="button" disabled={!online || !capable || busy || view.busy} onClick={() => void action("query")}><RefreshCw size={15}/>查询原任务</button><button className="button" disabled={busy} onClick={() => void refresh()}>刷新结果</button></div>
      <p className="git-hint">同一 SQL 任务只执行一次。结果待确认时查询原任务；重新执行须重新预检并确认，已提交变更不会自动回滚。</p>
    </section>}
    {!!history.length && <section className="panel" style={{ padding: 24 }}><h2>最近 SQL 任务</h2><div style={{ display: "grid", gap: 10, marginTop: 14 }}>{history.map(h => <button key={h.plan.id} className="button" style={{ textAlign: "left", justifyContent: "space-between", height: "auto", whiteSpace: "normal", overflowWrap: "anywhere" }} disabled={busy} onClick={() => { const token = ++generation.current;setConfirm(null);setView(h);void request<{ view: View }>("/api/manual-sql?planId=" + h.plan.id).then(r => { if (generation.current === token) setView(r.view); }).catch(e => { if (generation.current === token) setError(errorMessage(e)); }); }}>{h.plan.serviceName} · {new Date(h.plan.createdAt).toLocaleString("zh-CN")} · {h.plan.files.length} 个文件</button>)}</div></section>}
    {confirm && view?.plan.id === confirm.id && <Modal title="确认手动执行 SQL" close={() => { if (!busy) setConfirm(null); }}><div className="modal-content"><p>服务连接：{view.plan.serviceName}</p><p>数据库实例：<strong>{view.result?.target?.server}</strong></p><p>目标数据库：<strong>{view.result?.target?.database}</strong></p><ol>{view.plan.files.map(f => <li key={f.name} style={{ overflowWrap: "anywhere" }}>{f.name}</li>)}</ol><div className="inline-note"><TriangleAlert size={18}/><p>本次直接按上方顺序执行，不等待数据库备份。备份由服务器独立定时任务完成。失败停止后续脚本；此前已提交的 SQL 不会自动回滚。</p></div><label style={{ display: "flex", gap: 10, marginTop: 18 }}><input type="checkbox" checked={acknowledged} disabled={busy} onChange={e => setAcknowledged(e.target.checked)}/>我已核对目标数据库、SQL 内容和执行顺序</label>{error && <p role="alert" className="inline-error">{error}</p>}</div><footer className="modal-footer"><button className="button" disabled={busy} onClick={() => setConfirm(null)}>取消</button><button className="button primary" disabled={!acknowledged || !canExecute || busy} onClick={() => void action("execute")}>{busy ? <LoaderCircle className="spin" size={16}/> : <Check size={16}/>}执行 SQL</button></footer></Modal>}
  </div>;
}
