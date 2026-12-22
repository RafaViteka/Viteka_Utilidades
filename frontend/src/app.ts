import { Component, computed, inject, signal, effect, DestroyRef, HostListener } from '@angular/core';
import { FormsModule } from '@angular/forms';
import {
  DesktopBridge,
  AppState,
  UserView,
  Role,
  Utility,
  UpdateState,
  UpdateHistory,
  NixFarmaState,
  NixFarmaResponse,
} from './bridge';
import { AuditComponent } from './settings/audit';
import { EditActionsComponent } from './edit-actions';
import { IconComponent } from './icon';
import { PharmacySettingsComponent } from './settings/pharmacy';
import { TenenciaComponent } from './apps/tenencia/tenencia';
type Page =
  | 'Inicio'
  | 'Aplicaciones'
  | 'Actualizaciones'
  | 'Favoritos'
  | 'Auditoría'
  | 'Usuarios'
  | 'Utilidades'
  | 'Mi cuenta'
  | 'Configuración';
type NavItem = { name: string; icon: string; page: Page; utility?: string };
type Command = { label: string; hint: string; icon: string; run: () => void };
export type TenenciaSummary = { total: number; covered: number; shortfall: number; checkedAt: string };
const TENENCIA = 'tenencia-obligatoria';
const SETTINGS_PAGES: Page[] = ['Configuración', 'Mi cuenta', 'Usuarios', 'Utilidades', 'Actualizaciones', 'Auditoría'];
@Component({
  selector: 'viteka-app',
  standalone: true,
  imports: [IconComponent, FormsModule, PharmacySettingsComponent, TenenciaComponent, AuditComponent, EditActionsComponent],
  templateUrl: './app.html',
})
export class AppComponent {
  readonly bridge = inject(DesktopBridge);
  readonly user = this.bridge.user;
  readonly page = signal<Page>('Inicio');
  readonly version = signal('');
  readonly reviewMode = signal(false);
  readonly displayVersion = computed(() => this.formatVersion(this.version()));
  formatVersion(v?: string | null) {
    const m = v?.match(/^(\d+)\.(\d+)\.(\d+)$/);
    if (!m) return v || '';
    const base = m[1]+'.'+m[2].padStart(2,'0');
    return this.reviewMode() ? base+'.'+m[3].padStart(3,'0') : base;
  }
  readonly reviewDeviceId = signal('');
  async copyReviewId() {
    try {
      await this.bridge.call('review.copyId');
      this.notify('Identificador del PC copiado.');
    } catch (e) {
      this.error.set(this.message(e));
    }
  }
  readonly loading = signal(true);
  readonly error = signal('');
  readonly busy = signal(false);
  readonly nav = computed<NavItem[]>(() => [
    { name: 'Inicio', icon: 'home', page: 'Inicio' },
    { name: 'Aplicaciones', icon: 'grid', page: 'Aplicaciones' },
    ...(this.user()?.role !== 'User' ? [{ name: 'Favoritos', icon: 'star', page: 'Favoritos' as Page }] : []),
    { name: 'Configuración', icon: 'settings', page: 'Configuración' },
  ]);
  /** Accesos directos de la barra lateral: las utilidades que el usuario marca con la estrella. */
  readonly shortcuts = computed<NavItem[]>(() =>
    this.favoriteUtilities().map((u) => ({
      name: u.name,
      icon: this.utilityIcon(u.id),
      page: 'Aplicaciones' as Page,
      utility: u.id,
    })),
  );
  readonly hasTenencia = computed(() => this.utilities().some((u) => u.id === TENENCIA));
  readonly favorites = signal<string[]>([]);
  readonly appCards = computed<Utility[]>(() => this.user()?.canManageUsers
    ? [...this.utilities(), {id:'scheduled',name:'Tareas programadas',description:'Consulta el horario y gestiona las pausas del reinicio del servidor.'}]
    : this.utilities());
  readonly favoriteUtilities = computed(() => this.appCards().filter((u) => this.favorites().includes(u.id)));
  readonly tenenciaSummary = signal<TenenciaSummary | null>(null);
  readonly ready = signal(false);
  readonly updatePrompt = signal(false);
  readonly paletteOpen = signal(false);
  readonly paletteQuery = signal('');
  readonly paletteIndex = signal(0);
  readonly tenenciaSearch = signal('');
  readonly toastKind = signal<'ok' | 'warn'>('ok');
  readonly settingsTabs = computed(() => [
    { label: 'Mi cuenta', page: 'Mi cuenta' as Page },
    ...(this.user()?.canManageUsers
      ? [
          { label: 'Usuarios', page: 'Usuarios' as Page },
          { label: 'Acceso a aplicaciones', page: 'Utilidades' as Page },
          { label: 'Auditoría', page: 'Auditoría' as Page },
        ]
      : []),
    { label: 'Actualizaciones', page: 'Actualizaciones' as Page },
  ]);
  readonly commands = computed<Command[]>(() => {
    const u = this.user();
    if (!u) return [];
    const list: Command[] = [
      { label: 'Inicio', hint: 'Asistencia y recursos', icon: 'home', run: () => this.go('Inicio') },
      { label: 'Aplicaciones', hint: 'Tus aplicaciones', icon: 'grid', run: () => this.go('Aplicaciones') },
    ];
    if (this.hasTenencia())
      list.push({
        label: 'Tenencia obligatoria',
        hint: 'Existencias mínimas',
        icon: 'shield',
        run: () => this.openTenencia(),
      });
    if (u.role !== 'User')
      list.push({ label: 'Favoritos', hint: 'Accesos habituales', icon: 'star', run: () => this.go('Favoritos') });
    list.push(
      { label: 'Mi cuenta', hint: 'Configuración', icon: 'user', run: () => this.go('Mi cuenta') },
      {
        label: 'Cambiar mi contraseña',
        hint: 'Mi cuenta',
        icon: 'key',
        run: () => {
          this.go('Mi cuenta');
          this.openSetting('password');
        },
      },
      {
        label: 'Apariencia',
        hint: 'Claro, oscuro o automático',
        icon: 'palette',
        run: () => {
          this.go('Mi cuenta');
          this.openSetting('appearance');
        },
      },
    );
    if (u.canManageUsers)
      list.push(
        { label: 'Usuarios', hint: 'Cuentas y permisos', icon: 'users', run: () => this.go('Usuarios') },
        {
          label: 'Utilidades por usuario',
          hint: 'Habilitar utilidades',
          icon: 'grid',
          run: () => this.go('Utilidades'),
        },
        {
          label: 'Datos de la farmacia',
          hint: 'Provincia y contacto',
          icon: 'home',
          run: () => {
            this.go('Configuración');
            this.openSetting('pharmacy');
          },
        },
        { label: 'Auditoría', hint: 'Registro de operaciones', icon: 'clock', run: () => this.go('Auditoría') },
      );
    list.push({
      label: 'Actualizaciones',
      hint: this.update()?.available ? 'Versión ' + this.update()?.version + ' disponible' : 'Buscar versiones',
      icon: 'download',
      run: () => this.go('Actualizaciones'),
    });
    if (u.canConfigure)
      list.push({
        label: 'Conexión a Nixfarma',
        hint: 'Solo Viteka',
        icon: 'leaf',
        run: () => {
          this.go('Configuración');
          this.openSetting('connection');
        },
      });
    list.push(
      {
        label: 'Portal de soporte',
        hint: 'Crear o consultar solicitud',
        icon: 'user',
        run: () => this.open('support'),
      },
      { label: 'Abrir AnyDesk', hint: 'Ayuda remota', icon: 'monitor', run: () => this.open('anydesk') },
    );
    return list;
  });
  readonly paletteResults = computed<Command[]>(() => {
    const q = this.normalize(this.paletteQuery().trim());
    const found = q
      ? this.commands().filter((c) => this.normalize(c.label + ' ' + c.hint).includes(q))
      : this.commands();
    if (q && this.hasTenencia())
      found.push({
        label: 'Buscar «' + this.paletteQuery().trim() + '» en Tenencia',
        hint: 'Grupo, artículo o código nacional',
        icon: 'search',
        run: () => this.openTenencia(this.paletteQuery().trim()),
      });
    return found;
  });
  readonly paletteActive = computed(() => Math.min(this.paletteIndex(), Math.max(this.paletteResults().length - 1, 0)));
  readonly settingDialog = signal<'password' | 'appearance' | 'startup' | 'connection' | 'pharmacy' | null>(null);
  readonly reduceMotion = signal(this.read<boolean>('appearance.reduceMotion') === true);
  readonly draftReduceMotion = signal(false);
  readonly draftTheme = signal('auto');
  readonly draftStart = signal(false);
  readonly selectedUtility = signal<string | null>(null);
  readonly schemaMessage = signal('');
  readonly schemaBusy = signal(false);
  readonly inSettings = computed(() => SETTINGS_PAGES.includes(this.page()));
  readonly inTenencia = computed(() => this.page() === 'Aplicaciones' && this.selectedUtility() === TENENCIA);
  readonly collapsed = signal(false);
  readonly portalOpen = signal(false);
  readonly portalShown = signal(false);
  async portalView(mode:'show'|'hide'|'close'){
    const width=document.querySelector('aside')?.getBoundingClientRect().width??220;
    try{const r=await this.bridge.call<{available:boolean}>('portal.view',{mode,width});
      if(!r.available||mode==='close')this.portalOpen.set(false);
      this.portalShown.set(r.available&&mode==='show');
    }catch{this.portalShown.set(false)}
  }
  readonly theme = signal('auto');
  readonly systemDark = signal(matchMedia('(prefers-color-scheme: dark)').matches);
  readonly openFavorites = signal(false);
  readonly resources = [
    { id: 'manuals', icon: 'book', title: 'Manuales Nixfarma', description: 'Manuales y documentación' },
    { id: 'training', icon: 'video', title: 'Vídeos y formación', description: 'Canal de YouTube Viteka' },
    { id: 'website', icon: 'globe', title: 'Web Viteka', description: 'Servicios y novedades' },
  ];
  readonly utilities = signal<Utility[]>([]);
  readonly users = signal<UserView[]>([]);
  readonly remoteReady = signal(true);
  readonly permissionCatalog = signal<Utility[]>([]);
  readonly capabilityCatalog = signal<Utility[]>([]);
  readonly dialog = signal<'ticket' | 'remote' | null>(null);
  readonly darkNow=computed(()=>this.theme()==='dark'||(this.theme()==='auto'&&this.systemDark()));
  readonly alerts=signal<string[]>([]);
  readonly unread=signal(false);
  private readonly watchAccount=computed(()=>this.user()?.canManageUsers&&!this.user()?.mustChangePassword?this.user()?.id:null);
  readonly restartNotice=signal('');
  readonly imminent=signal(false);
  private warnedFor='';
  private restartRead=0;
  private updateRestartNotice(data:any){
    const row=(data.inventory??[]).find((item:any)=>/^\\Viteka\\Reinicio diario$/i.test(item.path)||!!data.target&&data.target===item.path);
    this.imminent.set(false);
    this.restartNotice.set('');
    if(!row)return;
    if(!row.enabled){
      this.warnedFor='';
      this.restartNotice.set('Reinicio pausado');
      return;
    }
    const next=String(row.next||'');
    const parts=/^(\d\d)\/(\d\d)\/(\d{4}) (\d\d):(\d\d)$/.exec(next);
    if(!parts)return;
    const when=new Date(+parts[3],+parts[2]-1,+parts[1],+parts[4],+parts[5]);
    const remaining=Math.ceil((when.getTime()-Date.now())/60000);
    if(remaining>0&&remaining<=15){
      const label='Reinicio en '+remaining+' min';
      this.restartNotice.set(label);
      this.imminent.set(true);
      if(this.warnedFor!==next){
        this.warnedFor=next;
        this.notify('Reinicio de '+data.server+' a las '+next.slice(-5)+'. Guarda tu trabajo.','warn');
      }
    }else if(row.skipped?.length||data.dates?.length){
      this.restartNotice.set('Próximo reinicio · '+next);
    }
  }
  async showNotices(panel:HTMLDialogElement){
    const wasOpen=this.portalShown();
    if(wasOpen)await this.portalView('hide');
    if(!panel.isConnected)return;
    if(wasOpen)panel.addEventListener('close',()=>{if(this.portalOpen()&&this.user())void this.portalView('show')},{once:true});
    this.unread.set(false);
    panel.showModal();
  }
  async windowAction(operation:string){
    try{await this.bridge.call('window.control',{operation})}
    catch{if(operation!=='move')this.notify('No se pudo controlar la ventana.','warn')}
  }
  async switchAppearance(){
    const theme=this.darkNow()?'light':'dark';
    try{await this.bridge.call('settings.theme',{theme});this.theme.set(theme)}
    catch{this.notify('No se pudo guardar la apariencia.','warn')}
  }
  addAlert(message:string){
    if(!this.user()||!message)return;
    const time=new Date().toLocaleTimeString('es-ES',{hour:'2-digit',minute:'2-digit'});
    this.alerts.update(rows=>[time+' · '+message,...rows].slice(0,20));
    this.unread.set(true);
  }
  readonly toast = signal('');
  readonly historyOpen = signal(false);
  readonly history = signal<UpdateHistory | null>(null);
  readonly historyBusy = signal(false);
  readonly editorOpen = signal(false);
  readonly resetOpen = signal(false);
  readonly title = computed(() => (this.selectedUtility() ? 'Tenencia obligatoria' : this.page()));
  readonly subtitle = computed(() =>
    this.selectedUtility()
      ? 'Existencias mínimas según el listado de tu provincia.'
      : {
          Inicio: 'Asistencia y recursos de tu farmacia.',
          Aplicaciones: 'Tus aplicaciones autorizadas, en un mismo lugar.',
          Actualizaciones: 'Novedades, versiones y mantenimiento.',
          Favoritos: 'Tus accesos habituales.',
          Auditoría: 'Registro de operaciones de la farmacia.',
          Usuarios: 'Cuentas, roles y acceso a las aplicaciones.',
          Utilidades: 'Habilita las utilidades que puede usar cada cuenta.',
          'Mi cuenta': 'Tu contraseña y preferencias personales.',
          Configuración: 'Tu cuenta, preferencias y opciones disponibles según tu perfil.',
        }[this.page()],
  );
  readonly update = this.bridge.updateNotice;
  readonly checking = signal(false);
  readonly updating = signal(false);
  readonly updateMessage = signal('');
  readonly nixState = signal<NixFarmaState | null>(null);
  readonly nixBusy = signal(false);
  readonly nixMessage = signal('');
  readonly nixResult = signal<NixFarmaResponse | null>(null);
  readonly oracleCodeLabel = computed(() => (this.nixResult()?.oracleCode ?? 0).toString().padStart(5, '0'));
  readonly showSecret = signal(false);
  readonly loginFailed = signal(false);
  private readonly motionPreference = matchMedia('(prefers-reduced-motion: reduce)');
  replayLogin(screen: HTMLElement) {
    if (this.busy() || this.reduceMotion() || this.motionPreference.matches) return;
    this.showSecret.set(false);
    this.loginFailed.set(false);
    screen.classList.add('reset-motion');
    void screen.offsetWidth;
    screen.classList.remove('reset-motion');
  }
  loginLight(event: PointerEvent) {
    if (this.reduceMotion() || this.motionPreference.matches || event.pointerType === 'touch') return;
    const target = event.currentTarget as HTMLElement;
    const x = event.clientX / window.innerWidth;
    const y = event.clientY / window.innerHeight;
    target.style.setProperty('--beam', (20 + 60 * x).toFixed(1) + '%');
    target.style.setProperty('--halo-x', ((x - 0.5) * 38).toFixed(1) + '%');
    target.style.setProperty('--halo-y', ((y - 0.5) * 30).toFixed(1) + '%');
  }
  loginName = '';
  loginPassword = '';
  currentPassword = '';
  newPassword = '';
  repeatPassword = '';
  editId: string | null = null;
  editName = '';
  editRole: Role = 'User';
  editActive = true;
  editPassword = '';
  editRepeat = '';
  editUtilityIds: string[] = [];
  editPermissionIds: string[] = [];
  resetId = '';
  resetName = '';
  resetPassword = '';
  resetRepeat = '';
  private toastTimer?: ReturnType<typeof setTimeout>;
  private lastWheel = 0;
  private previousFocus: HTMLElement | null = null;
  constructor() {
    window.addEventListener('viteka-portal-closed',()=>{this.portalOpen.set(false);this.portalShown.set(false)});
    const media = matchMedia('(prefers-color-scheme: dark)');
    const change = () => this.systemDark.set(media.matches);
    media.addEventListener('change', change);
    const wheel = (e: WheelEvent) => {
      if (!e.ctrlKey) return;
      e.preventDefault();
      const now = performance.now();
      if (now - this.lastWheel < 80) return;
      this.lastWheel = now;
      void this.setZoom(this.bridge.zoom() + (e.deltaY < 0 ? 10 : -10));
    };
    document.addEventListener('wheel', wheel, { passive: false });
    const sessionTimer = setInterval(() => {
      if (this.user() && !this.busy()) void this.refreshSession();
    }, 60000);
    inject(DestroyRef).onDestroy(() => {
      media.removeEventListener('change', change);
      document.removeEventListener('wheel', wheel);
      clearTimeout(this.toastTimer);
      clearInterval(sessionTimer);
    });
    effect((cleanup) => {
      const account=this.watchAccount();
      this.restartNotice.set('');
      this.imminent.set(false);
      this.warnedFor='';
      if(!account)return;
      let active=true,reading=false;
      const check=async()=>{
        if(this.taskBusy()||this.timer||reading)return;
        reading=true;
        const id=++this.restartRead;
        try{
          const data=await this.bridge.call<any>('restart',{action:'state',revision:'',dates:[]});
          if(active&&id===this.restartRead&&this.user()?.id===account)this.updateRestartNotice(data);
        }catch{if(active&&id===this.restartRead)this.restartNotice.set('')}
        finally{reading=false}
      };
      const start=window.setTimeout(check,2500);
      const poll=window.setInterval(check,60000);
      cleanup(()=>{active=false;window.clearTimeout(start);window.clearInterval(poll)});
    });
    effect(() => {
      document.documentElement.classList.toggle('still', this.reduceMotion());
    });
    effect(() => {
      const dark = this.theme() === 'dark' || (this.theme() === 'auto' && this.systemDark());
      document.documentElement.dataset['theme'] = dark ? 'dark' : 'light';
      void this.bridge.call('window.appearance', { dark, integrated: !!this.user() && !this.user()?.mustChangePassword }).catch(() => {});
    });
    effect(() => {
      const modal =
        this.settingDialog() ||
        this.dialog() ||
        this.historyOpen() ||
        this.editorOpen() ||
        this.resetOpen() ||
        this.updatePrompt() ||
        this.paletteOpen();
      if (modal) {
        this.previousFocus = document.activeElement as HTMLElement;
        setTimeout(
          () =>
            document
              .querySelector<HTMLElement>(this.paletteOpen() ? '.palette input' : '[role=dialog] button')
              ?.focus(),
          0,
        );
      } else if (this.previousFocus?.isConnected) this.previousFocus.focus();
    });
    effect(() => {
      if (!this.user()) {
        this.loginPassword = '';
        this.currentPassword = '';
        this.newPassword = '';
        this.repeatPassword = '';
        this.editPassword = '';
        this.editRepeat = '';
        this.resetPassword = '';
        this.resetRepeat = '';
        this.selectedUtility.set(null);
        this.schemaMessage.set('');
        this.nixMessage.set('');
        this.nixState.set(null);
        this.nixResult.set(null);
        this.users.set([]);
        this.utilities.set([]);
        this.settingDialog.set(null);
        this.dialog.set(null);
        this.historyOpen.set(false);
        this.editorOpen.set(false);
        this.resetOpen.set(false);
        this.updatePrompt.set(false);
        this.paletteOpen.set(false);
        this.ready.set(false);
        this.favorites.set([]);
      } else {
        if (!this.user()?.canConfigure) {
          this.nixState.set(null);
          this.nixResult.set(null);
        }
        if (!this.user()?.canManageUsers) this.users.set([]);
        if (!this.canGo(this.page())) this.page.set('Inicio');
        if (
          this.selectedUtility() &&
          this.user()?.role === 'User' &&
          !this.user()?.utilityIds.includes(this.selectedUtility()!)
        )
          this.selectedUtility.set(null);
      }
    });
    effect(() => {
      const state = this.update();
      if (state && !this.checking())
        this.updateMessage.set(
          state.message ||
            (state.checking
              ? 'Buscando nuevas versiones…'
              : state.available
                ? `Versión ${state.version} disponible.`
                : ''),
        );
    });
    // Ventana emergente: avisa una vez por versión y sesión de Windows a quien puede instalar en este equipo.
    effect(() => {
      const state = this.update(),
        u = this.user();
      if (!this.ready() || !u || u.mustChangePassword || !state?.available || !state.version) return;
      if (!u.canInstallUpdates || !state.canInstallHere || this.updating() || this.bridge.installing()) return;
      if (sessionStorage.getItem(this.promptKey(state.version)) === '1') return;
      this.updatePrompt.set(true);
    });
    this.tenenciaSummary.set(this.read<TenenciaSummary>('tenencia.summary'));
    void this.initialize();
  }
  readonly phaseLabels: Record<string, string> = {
    preparing: 'Preparando actualización',
    downloading: 'Descargando paquete',
    verifying: 'Verificando integridad',
    handoff: 'Preparando instalación y permiso de Windows',
    installing: 'Instalando; Viteka volverá a abrirse en Inicio',
    cancelled: 'Actualización cancelada',
    failed: 'No se pudo completar la actualización',
  };
  async cancelUpdate() {
    try {
      await this.bridge.call('update.cancel');
    } catch (e) {
      this.error.set(this.message(e));
    }
  }
  private promptKey(version: string) {
    return 'viteka.update-prompt.' + this.user()?.id + '.' + version;
  }
  private read<T>(key: string): T | null {
    try {
      const raw = localStorage.getItem('viteka.' + key);
      return raw ? (JSON.parse(raw) as T) : null;
    } catch {
      return null;
    }
  }
  private store(key: string, value: unknown) {
    try {
      localStorage.setItem('viteka.' + key, JSON.stringify(value));
    } catch {
      /* almacenamiento no disponible */
    }
  }
  private normalize(text: string) {
    return text
      .normalize('NFD')
      .replace(/[\u0300-\u036f]/g, '')
      .toLocaleLowerCase('es');
  }
  laterUpdate() {
    const v = this.update()?.version;
    if (v) sessionStorage.setItem(this.promptKey(v), '1');
    this.updatePrompt.set(false);
  }
  async installFromPrompt() {
    const v = this.update()?.version;
    if (v) sessionStorage.setItem(this.promptKey(v), '1');
    this.updatePrompt.set(false);
    this.go('Actualizaciones');
    await this.install();
  }
  viewUpdate() {
    this.laterUpdate();
    this.go('Actualizaciones');
  }
  utilityIcon(id: string) {
    return id === TENENCIA ? 'shield' : id === 'scheduled' ? 'clock' : 'grid';
  }
  navigate(item: NavItem) {
    if(this.portalShown())void this.portalView('hide');
    if (item.utility === TENENCIA) this.openTenencia();
    else if (item.utility) {
      this.go('Aplicaciones');
      this.openUtility(item.utility);
    } else this.go(item.page);
  }
  isActive(item: NavItem) {
    if (item.utility) return item.utility===TENENCIA && this.inTenencia();
    if (item.page === 'Configuración') return this.inSettings();
    if (item.page === 'Aplicaciones') return this.page() === 'Aplicaciones' && !this.inTenencia();
    return this.page() === item.page;
  }
  openTenencia(search = '') {
    if (!this.hasTenencia()) return;
    this.go('Aplicaciones');
    this.tenenciaSearch.set(search);
    this.openUtility(TENENCIA);
  }
  isFavorite(id: string) {
    return this.favorites().includes(id);
  }
  toggleFavorite(id: string, e?: Event) {
    e?.stopPropagation();
    const next = this.isFavorite(id) ? this.favorites().filter((x) => x !== id) : [...this.favorites(), id];
    this.favorites.set(next);
    this.store('favorites.' + this.user()?.id, next);
    this.notify(
      this.isFavorite(id)
        ? 'Acceso directo añadido a la barra lateral.'
        : 'Acceso directo quitado de la barra lateral.',
    );
  }
  onTenenciaSummary(summary: TenenciaSummary) {
    this.tenenciaSummary.set(summary);
    this.store('tenencia.summary', summary);
  }
  summaryTime(at?: string) {
    if (!at) return '';
    const d = new Date(at),
      today = new Date();
    const time = d.toLocaleTimeString('es-ES', { hour: '2-digit', minute: '2-digit' });
    return d.toDateString() === today.toDateString()
      ? 'hoy ' + time
      : d.toLocaleDateString('es-ES', { day: 'numeric', month: 'short' }) + ' ' + time;
  }
  initials(name: string) {
    const parts = name
      .replace(/[^\p{L}\p{N} ]/gu, ' ')
      .trim()
      .split(/\s+/);
    return (
      (parts[0]?.[0] ?? '') + (parts.length > 1 ? (parts[parts.length - 1][0] ?? '') : (parts[0]?.[1] ?? ''))
    ).toUpperCase();
  }
  openPalette() {
    this.paletteQuery.set('');
    this.paletteIndex.set(0);
    this.paletteOpen.set(true);
  }
  runCommand(command?: Command) {
    if (!command) return;
    this.paletteOpen.set(false);
    command.run();
  }
  paletteKey(e: KeyboardEvent) {
    const count = this.paletteResults().length;
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault();
      this.paletteIndex.set((this.paletteActive() + (e.key === 'ArrowDown' ? 1 : -1) + count) % Math.max(count, 1));
    } else if (e.key === 'Enter') {
      e.preventDefault();
      this.runCommand(this.paletteResults()[this.paletteActive()]);
    }
  }
  async initialize() {
    await this.loadPreferences();
    await this.refreshSession();
    this.loading.set(false);
  }
  async loadPreferences() {
    try {
      const s = await this.bridge.call<AppState>('app.state');
      this.version.set(s.version);
      this.reviewMode.set(s.reviewMode ?? false);
      this.reviewDeviceId.set(s.reviewDeviceId ?? '');
      this.theme.set(s.theme || 'auto');
      this.collapsed.set(s.sidebarCollapsed ?? false);
      this.openFavorites.set(s.openFavorites);
      this.bridge.zoom.set(s.zoomPercent ?? 100);
      if (!this.bridge.native) document.documentElement.style.setProperty('zoom', String(this.bridge.zoom() / 100));
    } catch {
      this.error.set('No se pudieron leer las preferencias.');
    }
  }
  async refreshSession() {
    try {
      const result = await this.bridge.call<{ user: UserView | null }>('auth.state');
      const before = this.user();
      this.user.set(result.user);
      if (result.user && !result.user.mustChangePassword && (!before || before.mustChangePassword)) {
        await this.afterLogin();
      }
    } catch {
      this.user.set(null);this.alerts.set([]);this.unread.set(false);
    }
  }
  async afterLogin() {
    await this.loadPreferences();
    await Promise.all([this.loadUtilities(), this.loadUpdateState()]);
    if (this.user()?.canConfigure) await this.loadNixFarma();
    const id = this.user()?.id;
    this.favorites.set(this.read<string[]>('favorites.' + id) ?? []);
    this.selectedUtility.set(null);
    this.page.set('Inicio');
    this.ready.set(true);
  }
  async login() {
    if (this.busy()) return;
    this.showSecret.set(false);
    this.loginFailed.set(false);
    this.busy.set(true);
    this.error.set('');
    try {
      const result = await this.bridge.call<{ user: UserView }>('auth.login', {
        name: this.loginName,
        password: this.loginPassword,
      });
      this.user.set(result.user);
      this.page.set('Inicio');
      if (!result.user.mustChangePassword) await this.afterLogin();
    } catch (e) {
      this.loginFailed.set(true);
      this.error.set(this.message(e));
    } finally {
      this.loginPassword = '';
      this.busy.set(false);
    }
  }
  async logout() {
    if(this.portalOpen())await this.portalView('close');
    try {
      await this.bridge.call('auth.logout');
    } finally {
      this.user.set(null);this.alerts.set([]);this.unread.set(false);
      this.currentPassword = '';
      this.newPassword = '';
      this.repeatPassword = '';
      this.editPassword = '';
      this.resetPassword = '';
      this.error.set('');
      this.page.set('Inicio');
    }
  }
  async changePassword() {
    if (this.newPassword !== this.repeatPassword) {
      this.error.set('Las contraseñas nuevas no coinciden.');
      return;
    }
    const wasInitial = this.user()?.mustChangePassword;
    this.busy.set(true);
    this.error.set('');
    try {
      const result = await this.bridge.call<{ user: UserView }>('auth.password', {
        currentPassword: this.currentPassword,
        newPassword: this.newPassword,
      });
      this.user.set(result.user);
      this.notify('Contraseña actualizada.');
      if (wasInitial) {
        this.page.set('Inicio');
        await this.afterLogin();
      } else this.closeModals(true);
    } catch (e) {
      this.error.set(this.message(e));
    } finally {
      this.currentPassword = '';
      this.newPassword = '';
      this.repeatPassword = '';
      this.busy.set(false);
    }
  }
  canGo(page: Page) {
    return (
      this.nav().some((item) => item.page === page) ||
      page === 'Mi cuenta' ||
      page === 'Actualizaciones' ||
      ((page === 'Usuarios' || page === 'Utilidades' || page === 'Auditoría') && !!this.user()?.canManageUsers)
    );
  }
  go(page: Page) {
    if (!this.canGo(page)) return;
    this.error.set('');
    this.selectedUtility.set(null);
    this.page.set(page);
    if (page === 'Usuarios' || page === 'Utilidades') void this.loadUsers();
    if (page === 'Actualizaciones') void this.loadUpdateState();
    if (page === 'Configuración' && this.user()?.canConfigure) void this.loadNixFarma();
    if (page === 'Inicio') this.tenenciaSummary.set(this.read<TenenciaSummary>('tenencia.summary'));
  }
  roleName(role: Role) {
    return role === 'SuperAdministrator'
      ? 'Superadministrador'
      : role === 'Administrator'
        ? 'Administrador'
        : 'Usuario';
  }
  canEdit(target: UserView) {
    return !!this.user()?.canManageUsers && (this.user()?.role === 'SuperAdministrator' || target.role === 'User');
  }
  async loadUsers() {
    try {
      const r = await this.bridge.call<{ users: UserView[]; utilities: Utility[]; permissions?: Utility[]; remoteAccessReady?: boolean }>(
        'users.list',
      );
      this.users.set(r.users);
      this.remoteReady.set(r.remoteAccessReady !== false);
      this.permissionCatalog.set(r.utilities);
      this.capabilityCatalog.set(r.permissions ?? []);
    } catch (e) {
      this.error.set(this.message(e));
    }
  }
  openUser(target?: UserView) {
    this.editId = target?.id ?? null;
    this.editName = target?.name ?? '';
    this.editRole = target?.role ?? 'User';
    this.editActive = target?.active ?? true;
    this.editUtilityIds = [...(target?.utilityIds ?? [])];
    this.editPermissionIds = [...(target?.permissionIds ?? [])];
    this.editPassword = '';
    this.editRepeat = '';
    this.error.set('');
    this.editorOpen.set(true);
  }
  toggleUtility(id: string, enabled: boolean) {
    this.editUtilityIds = enabled
      ? [...new Set([...this.editUtilityIds, id])]
      : this.editUtilityIds.filter((x) => x !== id);
  }
  togglePermission(id: string, enabled: boolean) {
    this.editPermissionIds = enabled
      ? [...new Set([...this.editPermissionIds, id])]
      : this.editPermissionIds.filter((x) => x !== id);
  }
  async saveUser() {
    if (!this.editId && this.editPassword !== this.editRepeat) {
      this.error.set('Las contraseñas no coinciden.');
      return;
    }
    this.busy.set(true);
    this.error.set('');
    try {
      if (this.editId) {
        const r = await this.bridge.call<{ user: UserView | null }>('users.modify', {
          id: this.editId,
          name: this.editName,
          role: this.editRole,
          active: this.editActive,
          utilityIds: this.editUtilityIds,
          permissionIds: this.editPermissionIds,
        });
        this.user.set(r.user);
      } else
        await this.bridge.call('users.create', {
          name: this.editName,
          role: this.editRole,
          password: this.editPassword,
          utilityIds: this.editUtilityIds,
          permissionIds: this.editPermissionIds,
        });
      this.editorOpen.set(false);
      await this.loadUsers();
      this.notify('Cuenta guardada.');
    } catch (e) {
      this.error.set(this.message(e));
    } finally {
      this.editPassword = '';
      this.editRepeat = '';
      this.busy.set(false);
    }
  }
  hasGrant(target: UserView, id: string) {
    return target.role === 'SuperAdministrator' || target.utilityIds.includes(id);
  }
  readonly grantUserId = signal('');
  readonly grantIds = signal<string[]>([]);
  readonly grantPermissionIds = signal<string[]>([]);
  readonly grantTarget = computed(() => this.users().find((u) => u.id === this.grantUserId()) ?? null);
  selectGrantUser(id: string) {
    this.grantUserId.set(id);
    this.grantIds.set([...(this.users().find((u) => u.id === id)?.utilityIds ?? [])]);
    this.grantPermissionIds.set([...(this.users().find((u) => u.id === id)?.permissionIds ?? [])]);
  }
  draftGrant(id: string, enabled: boolean) {
    this.grantIds.update((ids) => (enabled ? [...new Set([...ids, id])] : ids.filter((x) => x !== id)));
  }
  draftPermission(id: string, enabled: boolean) {
    this.grantPermissionIds.update((ids) => (enabled ? [...new Set([...ids, id])] : ids.filter((x) => x !== id)));
  }
  async saveGrants() {
    const target = this.grantTarget();
    if (!target || !this.canEdit(target) || target.role === 'SuperAdministrator' || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const r = await this.bridge.call<{ user: UserView | null }>('users.modify', {
        id: target.id,
        name: target.name,
        role: target.role,
        active: target.active,
        utilityIds: this.grantIds(),
        permissionIds: this.grantPermissionIds(),
      });
      this.user.set(r.user);
      await this.loadUsers();
      this.selectGrantUser(target.id);
      this.notify('Acceso a aplicaciones guardado para ' + target.name + '. Se han cerrado sus sesiones anteriores.');
    } catch (e) {
      this.error.set(this.message(e));
    } finally {
      this.busy.set(false);
    }
  }
  openReset(target: UserView) {
    if (target.id === this.user()?.id) {
      this.go('Mi cuenta');
      this.openSetting('password');
      return;
    }
    this.resetId = target.id;
    this.resetName = target.name;
    this.resetPassword = '';
    this.resetRepeat = '';
    this.error.set('');
    this.resetOpen.set(true);
  }
  async resetUserPassword() {
    if (this.resetPassword !== this.resetRepeat) {
      this.error.set('Las contraseñas no coinciden.');
      return;
    }
    this.busy.set(true);
    this.error.set('');
    try {
      await this.bridge.call('users.password', { id: this.resetId, password: this.resetPassword });
      this.resetOpen.set(false);
      await this.loadUsers();
      this.notify('Contraseña restablecida. Se pedirá cambiarla en el próximo acceso.');
    } catch (e) {
      this.error.set(this.message(e));
    } finally {
      this.resetPassword = '';
      this.resetRepeat = '';
      this.busy.set(false);
    }
  }
  openUtility(id: string) {
    if(id==='scheduled' && this.user()?.canManageUsers){
      setTimeout(()=>{
        const dialog=document.querySelector<HTMLDialogElement>('#scheduled');
        if(dialog && !dialog.open){dialog.showModal();void this.loadTasks()}
      });
      return;
    }
    if (id === 'tenencia-obligatoria' && this.utilities().some((u) => u.id === id)) {
      this.selectedUtility.set(id);
      this.error.set('');
    }
  }
  async inspectSchema() {
    if (this.schemaBusy() || this.nixBusy() || this.updating()) return;
    this.clearConnectionFeedback();
    this.schemaBusy.set(true);
    this.schemaMessage.set('Comprobando tablas en modo de solo lectura…');
    try {
      const r = await this.bridge.call<{ message: string }>('tenencia.schema');
      this.schemaMessage.set(r.message);
    } catch (e) {
      this.schemaMessage.set(this.message(e));
    } finally {
      this.schemaBusy.set(false);
    }
  }
  async loadUtilities() {
    try {
      const r = await this.bridge.call<{ utilities: Utility[] }>('utilities.list');
      this.utilities.set(r.utilities ?? []);
    } catch (e) {
      this.error.set(this.message(e));
    }
  }
  openSetting(kind: 'password' | 'appearance' | 'startup' | 'connection' | 'pharmacy') {
    if ((kind === 'connection' && !this.user()?.canConfigure) || (kind === 'pharmacy' && !this.user()?.canManageUsers))
      return;
    this.error.set('');
    this.currentPassword = '';
    this.newPassword = '';
    this.repeatPassword = '';
    this.draftReduceMotion.set(this.reduceMotion());
    this.draftTheme.set(this.theme());
    this.draftStart.set(this.openFavorites());
    this.settingDialog.set(kind);
    if (kind === 'connection') {
      if (!this.nixBusy() && !this.schemaBusy()) this.clearConnectionFeedback();
      void this.loadNixFarma();
    }
  }
  async savePreference() {
    this.busy.set(true);
    this.error.set('');
    try {
      if (this.settingDialog() === 'appearance') {
        const theme = this.draftTheme();
        await this.bridge.call('settings.theme', { theme });
        this.theme.set(theme);
        this.reduceMotion.set(this.draftReduceMotion());
        this.store('appearance.reduceMotion', this.reduceMotion());
      } else {
        const enabled = this.draftStart();
        await this.bridge.call('settings.start', { enabled });
        this.openFavorites.set(enabled);
      }
      this.closeModals(true);
      this.notify('Preferencia guardada.');
    } catch (e) {
      this.error.set(this.message(e));
    } finally {
      this.busy.set(false);
    }
  }
  pharmacySaved() {
    this.closeModals(true);
    this.notify('Datos de la farmacia guardados.');
  }
  async setStart(e: Event) {
    const enabled = (e.target as HTMLInputElement).checked;
    try {
      await this.bridge.call('settings.start', { enabled });
      this.openFavorites.set(enabled);
    } catch (e) {
      this.error.set(this.message(e));
    }
  }
  async setTheme(e: Event) {
    const theme = (e.target as HTMLSelectElement).value;
    try {
      await this.bridge.call('settings.theme', { theme });
      this.theme.set(theme);
    } catch (e) {
      this.error.set(this.message(e));
    }
  }
  async toggleSidebar() {
    const value = !this.collapsed();
    this.collapsed.set(value);
    if(this.portalShown())setTimeout(()=>void this.portalView('show'),250);
    try {
      await this.bridge.call('settings.sidebar', { collapsed: value });
    } catch (e) {
      this.error.set(this.message(e));
    }
  }
  async setZoom(percent: number) {
    const value = Math.max(50, Math.min(200, percent));
    this.bridge.zoom.set(value);
    try {
      const r = await this.bridge.call<{ percent: number }>('window.zoom', { percent: value });
      this.bridge.zoom.set(r.percent);
    } catch {
      this.notify('No se pudo guardar el zoom.', 'warn');
    }
  }
  taskDetails=signal(false);
  schedule=signal<any>(null);
  taskBusy=signal(false);taskMsg=signal('');
  mode='night';day='';endDay='';dates:string[]=[];
  timer?:number;
  addDay(){this.dates=[...new Set([...this.dates,this.day])].sort()}
  removeDay(d:string){this.dates=this.dates.filter(x=>x!==d)}
  planned(){
    const first=this.schedule()?.first;
    if(this.mode==='night')return this.schedule()?.nextDay===''?[]:[this.schedule()?.nextDay??first];
    if(this.mode==='dates')return this.dates;
    if(this.mode!=='range'||!this.day||this.day<first||this.endDay<this.day)return [];
    const count=(Date.parse(this.endDay)-Date.parse(this.day))/86400000+1;
    return count>90?[]:Array.from({length:count},(_,i)=>new Date(Date.parse(this.day)+i*86400000).toISOString().slice(0,10));
  }
  stopTasks(){this.editDaily.set(null);this.taskDetails.set(false);this.day=this.endDay="";this.taskFeedback.set('');window.clearInterval(this.timer);this.timer=undefined;this.schedule.set(null);this.dates=[];this.mode='night'}
  async loadTasks(){
    if(!this.timer)this.timer=window.setInterval(()=>{if(!document.querySelector('#scheduled[open]'))this.stopTasks();else void this.loadTasks()},15000);
    if(this.taskBusy())return;
    this.taskBusy.set(true);
    try{
      const data=await this.bridge.call<any>('restart',{action:'state',revision:'',dates:[]});
      const inFolder=(path:string)=>/^\\Viteka\\[^\\/]+$/i.test(path);
      data.inventory=(data.inventory??[]).filter((t:any)=>inFolder(t.path));
      if(data.target && !inFolder(data.target))data.error='El reinicio está fuera de la carpeta Viteka. Actualiza el servidor.';
      this.restartRead++;
      this.updateRestartNotice(data);
      this.schedule.set(data);
    }
    catch{this.restartNotice.set('');this.schedule.set(null);this.taskMsg.set('Servidor sin conexión o incompatible. No se pudo comprobar el estado.')}
    finally{this.taskBusy.set(false)}
  }
  taskFeedback=signal('');
  async taskShortcut(){
    try{
      const r=await this.bridge.call<{created:boolean}>('tasks.shortcut');
      this.taskFeedback.set(r.created?'Acceso disponible en el escritorio. Abre solo la ventana de pausa.':'No se pudo crear el acceso.');
    }catch{this.taskFeedback.set('Comprueba los permisos del escritorio y si ya hay otro acceso con ese nombre.')}
  }
  editDaily=signal<any>(null);
  dailyChoice='24h'; dailyDate=''; dailyTime='';
  tomorrow(){
    const d=new Date();d.setDate(d.getDate()+1);
    return [d.getFullYear(),String(d.getMonth()+1).padStart(2,'0'),String(d.getDate()).padStart(2,'0')].join('-');
  }
  dutyStart='';dutyEnd='';
  dutyDays(){
    const a=new Date(this.dutyStart),b=new Date(this.dutyEnd);
    const cursor=new Date(a);
    const max=new Date();max.setFullYear(max.getFullYear()+2);
    const dates:string[]=[];
    if(!this.dutyStart||!this.dutyEnd||!(a<b)||b>max||b.getTime()-a.getTime()>90*86400000)return dates;
    const [h,m]=String(this.editDaily()?.clock).split(':').map(Number);
    cursor.setHours(h,m,0,0);
    for(;cursor<b;cursor.setDate(cursor.getDate()+1)){
      if(cursor>=a&&cursor.getTime()>Date.now()+60000)dates.push(this.dateKey(cursor));
    }
    return dates;
  }
  addDuty(){
    const days=this.dutyDays();
    if(!days.length)return;
    const combined=[...new Set([...this.skipped,...days])].sort();
    if(combined.length>90){this.taskFeedback.set('Máximo de 90 días sin reinicio.');return}
    this.skipped=combined;
    this.month=new Date(days[0]+'T12:00');
    this.dailyChoice='calendar';
    this.taskFeedback.set('');
  }
  month=new Date();
  skipped:string[]=[];
  dateKey(d:Date){
    return [d.getFullYear(),String(d.getMonth()+1).padStart(2,'0'),String(d.getDate()).padStart(2,'0')].join('-');
  }
  shiftMonth(step:number){this.month=new Date(this.month.getFullYear(),this.month.getMonth()+step,1)}
  monthTitle(){return this.month.toLocaleDateString('es-ES',{month:'long',year:'numeric'})}
  calendarDays(){
    const now=new Date(),last=new Date(now);
    last.setFullYear(last.getFullYear()+2);
    const y=this.month.getFullYear(),m=this.month.getMonth();
    const offset=(new Date(y,m,1).getDay()+6)%7;
    return Array.from({length:offset+new Date(y,m+1,0).getDate()},(_,i)=>{
      const date=new Date(y,m,i-offset+1),key=this.dateKey(date);
      return {key,number:i-offset+1,blocked:new Date(key+'T'+this.editDaily()?.clock).getTime()<=now.getTime()+60000||key>this.dateKey(last)};
    });
  }
  selectSkip(key:string){
    this.skipped=this.skipped.includes(key)?this.skipped.filter(k=>k!==key):[...this.skipped,key].sort();
  }
  tooManyPeriods(){
    return this.skipped.filter((k,i)=>!i||Date.parse(k)-Date.parse(this.skipped[i-1])!==86400000).length>47;
  }
  calendarNext(){
    const now=new Date(),d=new Date(this.dateKey(now)+'T'+this.editDaily()?.clock);
    if(d.getTime()<=now.getTime()+60000)d.setDate(d.getDate()+1);
    while(this.skipped.includes(this.dateKey(d)))d.setDate(d.getDate()+1);
    return d.toLocaleString('es-ES',{day:'2-digit',month:'long',year:'numeric',hour:'2-digit',minute:'2-digit'});
  }
  manageDaily(item:any){
    this.month=new Date();
    const start=new Date(),end=new Date();end.setDate(end.getDate()+1);
    this.dutyStart=this.dateKey(start)+'T09:00';
    this.dutyEnd=this.dateKey(end)+'T09:00';
    this.skipped=[...(item.skipped??[])];
    this.dailyTime=item.clock;
    this.dailyChoice=item.clock?(item.enabled?'24h':'time'):item.enabled?'disable':'enable';
    this.dailyDate=this.tomorrow();
    this.taskFeedback.set('');
    this.editDaily.set(item);
  }
  async applyDaily(){
    const item=this.editDaily();
    if(!item||this.taskBusy())return;
    const mode=this.dailyChoice;
    const option=mode==='calendar'?'days='+this.skipped.join(','):mode==='time'?this.dailyTime:mode==='date'?this.dailyDate:mode;
    const action=['enable','disable'].includes(mode)?mode:'schedule';
    this.taskBusy.set(true);
    try{
      const r=await this.bridge.call<{saved:boolean}>('restart',{action,revision:item.token,dates:action==='schedule'?[option]:[]});
      if(!r.saved)throw new Error();
      this.addAlert('Reinicio diario · '+(mode==='calendar'?'Días excluidos · '+this.skipped.length:mode==='date'?'Reanudar el '+option:mode==='time'?'Nueva hora '+option:mode.endsWith('h')?'Pausa de '+mode:mode==='disable'?'Pausa indefinida':'Horario reactivado'));
      this.taskFeedback.set('Cambio verificado en Windows. Consulta la próxima ejecución en la tabla.');
      this.editDaily.set(null);
    }catch{this.taskFeedback.set('Windows no confirmó el cambio. Revisa los permisos y vuelve a abrir la tarea.')}
    finally{this.taskBusy.set(false);if(this.timer)await this.loadTasks()}
  }
  async toggleScheduled(item:any){
    if(this.taskBusy()||!item.token)return;
    const label=item.localDaily?(item.enabled?'Pausar hasta reactivación manual':'Reactivar'):(item.enabled?'Deshabilitar':'Habilitar');
    if(!confirm(label+' '+item.path+' en '+this.schedule().server+'? '+(item.enabled?'No detiene una ejecución en curso.':'Windows puede ejecutar tareas pendientes.')))return;
    this.taskBusy.set(true);
    try{
      const r=await this.bridge.call<{saved:boolean}>('restart',{action:item.enabled?'disable':'enable',revision:item.token,dates:[]});
      this.taskFeedback.set(r.saved?'Estado verificado en Windows.':'No se confirmó el cambio. Actualiza el servidor.');
    }catch{this.taskFeedback.set('No se pudo confirmar el cambio. Revisa los permisos y el estado de la tarea.')}
    finally{this.taskBusy.set(false);if(this.timer)await this.loadTasks()}
  }
  async changeTask(action:string){
    const s=this.schedule(),dates=action==='pause'?this.planned():[];
    if(!confirm(s.server+' · '+(action==='resume'?'Reactivar el horario':action==='forever'?'Pausar indefinidamente':'Pausar '+dates.join(', '))))return;
    this.taskBusy.set(true);
    try{await this.bridge.call('restart',{action,revision:s.revision,dates});this.taskFeedback.set(action==='resume'?'Pausa cancelada. Se ha recuperado el horario sin reiniciar el equipo.':'Pausa confirmada.')}
    catch(e){this.taskFeedback.set(this.message(e))}
    finally{this.taskBusy.set(false);if(this.timer)await this.loadTasks()}
  }
  availableAccounts=signal<any[]>([]);
  portalMessage=signal('');
  portalRoles=[{id:'User',name:'Usuarios'},{id:'Administrator',name:'Administradores'},{id:'SuperAdministrator',name:'Superadministradores'}];
  account={id:'',label:'',email:'',password:'',roles:[] as string[],users:[] as string[]};
  editingProfile=signal(false);
  async comparePortal(){
    try{
      const response=await this.bridge.call<{opened:boolean}>('portal.compare');
      if(!response.opened)throw new Error();
      this.portalMessage.set('Comparación abierta en una ventana independiente.');
    }catch{this.portalMessage.set('No se pudo abrir la comparación. Comprueba el instalador de pruebas.')}
  }
  beginProfiles(){
    this.resetAccount();this.availableAccounts.set([]);this.users.set([]);
    this.portalMessage.set('Consultando perfiles…');void this.loadUsers();void this.portalAction('list');
  }
  grants(a:{roles:string[],users:string[]}){
    return [...this.portalRoles.filter(r=>a.roles.includes(r.id)).map(r=>r.name),
      ...a.users.map(id=>this.users().find(u=>u.id===id)?.name||'Usuario no disponible')].join(' · ');
  }
  resetAccount(){this.editingProfile.set(false);this.account={id:'',label:'',email:'',password:'',roles:[],users:[]}}
  editAccount(a:any){this.resetAccount();this.editingProfile.set(true);this.account={...this.account,id:a.id,label:a.label,users:[...a.users],roles:[...a.roles]}}
  toggleGrant(list:string[],id:string){if(list.includes(id))list.splice(list.indexOf(id),1);else list.push(id)}
  async portalAction(action:string,id=''){
    if(action==='delete'&&!confirm('¿Eliminar esta cuenta de Conecta?'))return;
    try{
      if(action==='open')this.portalMessage.set('Abriendo el portal…');
      const payload=action==='save'?{...this.account,action}:{action,id};
      this.account.password='';
      const res=await this.bridge.call<any>('portal',payload);
      if(action==='open'){
        if(!res?.opened)throw new Error('No se pudo abrir el portal.');
        document.querySelector<HTMLDialogElement>('#accounts')?.close();
        this.portalOpen.set(true);this.portalShown.set(true);
        requestAnimationFrame(()=>void this.portalView('show'));
        return;
      }
      if(action==='list'){
        this.availableAccounts.set(res.accounts);
        this.portalMessage.set(this.page()==='Configuración'
          ? (res.accounts.some((a:any)=>a.manage)?'Perfiles disponibles':'Crea el primer perfil para esta aplicación.')
          : (res.accounts.some((a:any)=>a.allowed)?'Elige un perfil. El correo y la contraseña se rellenarán en cada paso del acceso.':'No tienes perfiles asignados. Consulta con el titular.'));
      }else{this.resetAccount();await this.portalAction('list')}
    }catch(e){this.portalMessage.set(this.message(e))}
  }
  async open(id: string) {
    if(id==='support'){
      if(this.portalOpen()){await this.portalView('show');return;}
      this.dialog.set(null);
      if(this.page()!=='Inicio')this.go('Inicio');
      this.availableAccounts.set([]);this.resetAccount();this.portalMessage.set('Consultando cuentas…');
      setTimeout(()=>document.querySelector<HTMLDialogElement>('#accounts')?.showModal());
      await this.portalAction('list');return;
    }
    try {
      const r = await this.bridge.call<{ opened: boolean }>('resource.open', { id });
      if (id === 'anydesk' && !r.opened) {
        this.notify('No encontramos AnyDesk en sus ubicaciones habituales.', 'warn');
        this.dialog.set('remote');
      }
    } catch (e) {
      this.notify(this.message(e), 'warn');
    }
  }
  async copy(id: string) {
    try {
      await this.bridge.call('clipboard.copy', { id });
      this.notify('Correo copiado.');
    } catch (e) {
      this.notify(this.message(e), 'warn');
    }
  }
  async loadUpdateState() {
    try {
      this.update.set(await this.bridge.call<UpdateState>('update.state'));
    } catch (e) {
      this.updateMessage.set(this.message(e));
    }
  }
  async checkUpdates() {
    this.checking.set(true);
    this.updateMessage.set('Buscando nuevas versiones…');
    try {
      const r = await this.bridge.call<UpdateState>('update.check');
      this.update.set(r);
      this.updateMessage.set(
        r.message ||
          (r.available ? `Versión ${r.version} disponible.` : 'No hay una versión posterior verificable disponible.'),
      );
    } catch (e) {
      this.updateMessage.set(this.message(e));
    } finally {
      this.checking.set(false);
    }
  }
  async install() {
    this.updating.set(true);
    this.error.set('');
    this.updateMessage.set('');
    this.bridge.progress.set(null);
    try {
      const r = await this.bridge.call<{ cancelled?: boolean }>('update.install');
      if (r.cancelled) this.updateMessage.set('Instalación cancelada. Puedes seguir usando esta versión.');
    } catch (e) {
      this.updateMessage.set(this.message(e));
    } finally {
      this.updating.set(false);
    }
  }
  async publication() {
    try {
      await this.bridge.call('update.publication');
    } catch (e) {
      this.updateMessage.set(this.message(e));
    }
  }
  async showHistory() {
    this.historyOpen.set(true);
    this.historyBusy.set(true);
    try {
      this.history.set(await this.bridge.call<UpdateHistory>('update.history'));
    } catch (e) {
      this.history.set({ local: [], published: [], message: this.message(e) });
    } finally {
      this.historyBusy.set(false);
    }
  }
  eventName(kind: string) {
    return (
      (
        {
          version_started: 'Versión ejecutada',
          installer_started: 'Instalador iniciado',
          check_succeeded: 'Búsqueda completada',
          check_failed: 'Búsqueda sin conexión',
        } as Record<string, string>
      )[kind] || kind
    );
  }
  formatDate(value?: string) {
    return value ? new Date(value).toLocaleString('es-ES') : 'Todavía no se ha comprobado';
  }
  async loadNixFarma() {
    try {
      const state = await this.bridge.call<NixFarmaState>('nixfarma.status');
      if (typeof state.configured === 'boolean') this.nixState.set(state);
      if (state.message && !this.nixBusy() && !this.schemaBusy()) {
        this.clearConnectionFeedback();
        this.nixMessage.set(state.message);
      }
    } catch (e) {
      if (!this.nixBusy() && !this.schemaBusy()) {
        this.clearConnectionFeedback();
        this.nixMessage.set(this.message(e));
      }
    }
  }
  async connectionAction(action: 'configure' | 'test' | 'forget') {
    if (this.nixBusy() || this.schemaBusy() || this.updating()) return;
    const previous = { message: this.nixMessage(), result: this.nixResult(), schema: this.schemaMessage() };
    this.clearConnectionFeedback();
    this.nixBusy.set(true);
    this.nixMessage.set(action === 'test' ? 'Probando conexión de solo lectura…' : '');
    try {
      const r = await this.bridge.call<NixFarmaResponse>('nixfarma.' + action);
      if (r.state) this.nixState.set(r.state);
      if (r.cancelled) {
        this.nixMessage.set(previous.message);
        this.nixResult.set(previous.result);
        this.schemaMessage.set(previous.schema);
        return;
      }
      if (r.message) this.nixMessage.set(r.message);
      if (action === 'test') this.nixResult.set(r);
      else if (r.state && !r.busy && !r.message) {
        this.nixMessage.set(
          action === 'configure'
            ? 'Conexión guardada. Pulsa Probar conexión para verificarla.'
            : 'Se ha eliminado la conexión guardada en el servidor.',
        );
      }
      if (action === 'configure' && r.state?.configured && !r.busy) {
        if (this.settingDialog() === 'connection') this.closeModals(true);
        this.notify('Conexión guardada.');
      }
    } catch (e) {
      this.nixMessage.set(this.message(e));
    } finally {
      this.nixBusy.set(false);
    }
  }
  private clearConnectionFeedback() {
    this.schemaMessage.set('');
    this.nixMessage.set('');
    this.nixResult.set(null);
  }
  notify(message: string, kind: 'ok' | 'warn' = 'ok') {
    this.addAlert(message);this.toastKind.set(kind);
    this.toast.set(message);
    clearTimeout(this.toastTimer);
    this.toastTimer = setTimeout(() => this.toast.set(''), 4000);
  }
  private message(error: unknown) {
    return error instanceof Error ? error.message : 'No se pudo completar la operación.';
  }
  closeModals(force = false) {
    if (this.busy() && !force) return;
    this.currentPassword = '';
    this.newPassword = '';
    this.repeatPassword = '';
    this.error.set('');
    this.settingDialog.set(null);
    this.dialog.set(null);
    this.historyOpen.set(false);
    this.editorOpen.set(false);
    this.resetOpen.set(false);
    this.paletteOpen.set(false);
    if (this.updatePrompt()) this.laterUpdate();
    this.editPassword = '';
    this.editRepeat = '';
    this.resetPassword = '';
    this.resetRepeat = '';
  }
  @HostListener('document:keydown', ['$event']) onKey(e: KeyboardEvent) {
    if (e.ctrlKey && ['+', '=', '-', '0'].includes(e.key)) {
      e.preventDefault();
      void this.setZoom(e.key === '0' ? 100 : this.bridge.zoom() + (e.key === '-' ? -10 : 10));
      return;
    }
    if (e.ctrlKey && e.key.toLowerCase() === 'k' && this.user() && !this.user()?.mustChangePassword) {
      e.preventDefault();
      if (this.paletteOpen()) this.paletteOpen.set(false);
      else this.openPalette();
      return;
    }
    if (e.key === 'Escape') {
      this.closeModals();
      return;
    }
    if (e.key === 'Tab') {
      const dialog = document.querySelector('[role=dialog]');
      if (!dialog) return;
      const controls = [
        ...dialog.querySelectorAll<HTMLElement>(
          'button:not([disabled]),input:not([disabled]),select:not([disabled]),a[href]',
        ),
      ].filter((el) => el.offsetParent !== null);
      const first = controls[0],
        last = controls[controls.length - 1];
      if (e.shiftKey && document.activeElement === first) {
        e.preventDefault();
        last?.focus();
      } else if (!e.shiftKey && document.activeElement === last) {
        e.preventDefault();
        first?.focus();
      }
    }
  }
}
