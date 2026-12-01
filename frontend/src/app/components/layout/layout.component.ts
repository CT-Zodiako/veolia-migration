import { Component, ElementRef, HostListener, OnDestroy, OnInit, ChangeDetectorRef, ViewChild, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterModule } from '@angular/router';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { forkJoin } from 'rxjs';
import { CommonPrimeNgModules } from '../../shared/primeng-imports';
import { AuthService, MenuPermission, Sistema, esOpcionSuperAdmin } from '../../services/auth.service';
import { AuthState } from '../../state/auth.state';
import { SidebarMenuService, MenuGroup, MenuSection } from '../../services/sidebar-menu.service';
import { ThemeService } from '../../services/theme.service';
import { ProfileComponent } from './profile/profile.component';
import { SupportErrorLogPanelComponent } from '../shared/support-error-log-panel.component';
import { AyudaFlotanteComponent } from '../shared/ayuda-flotante.component';
import { RUTA_INICIO_SUPERADMIN } from '../../guards/super-admin-exclusivo.guard';
import { PresenciaService } from '../../services/presencia.service';

@Component({
  selector: 'app-layout',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    RouterModule,
    ...CommonPrimeNgModules,
    ProfileComponent,
    SupportErrorLogPanelComponent,
    AyudaFlotanteComponent
  ],
  templateUrl: './layout.component.html',
  styleUrls: ['./layout.component.css']
})
export class LayoutComponent implements OnInit, OnDestroy {
  // odd/tasks/conectados.md T3 (S7): this shell exists only while a session is open (AuthGuard); it is destroyed
  // on logout or session end (navigation to /login) and created again after a new login.
  private readonly presencia = inject(PresenciaService);
  menuGroups: MenuGroup[] = [];
  menuSections: MenuSection[] = [];
  /** AUGE_MENU groups of the last load; the superadmin group is added on top from the session flag. */
  private gruposMenu: MenuGroup[] = [];
  usuario: any = null;
  sidebarCollapsed = false;
  sistemasDisponibles: Sistema[] = [];
  sistemaSeleccionadoId: number | null = null;
  cambiandoSistema = false;
  // A signal, so closing the selector from a document listener or code re-renders under zoneless change detection.
  readonly showSistemaDropdown = signal(false);
  @ViewChild('sistemaSwitch') private sistemaSwitch?: ElementRef<HTMLElement>;
  @ViewChild('sistemaTrigger') private sistemaTrigger?: ElementRef<HTMLButtonElement>;

  constructor(
    private authService: AuthService,
    private authState: AuthState,
    private router: Router,
    private cdr: ChangeDetectorRef,
    private sidebarMenuService: SidebarMenuService,
    readonly themeService: ThemeService
  ) {}

  ngOnInit(): void {
    const usuarioStr = localStorage.getItem('usuario');
    if (usuarioStr) {
      this.usuario = JSON.parse(usuarioStr);
    }
    this.sidebarCollapsed = localStorage.getItem('sidebarCollapsed') === 'true';
    this.authState.hydrate();
    this.sistemaSeleccionadoId = this.authState.sistema()?.SIST_ID ?? null;
    this.loadMenu();
    this.loadSistemasDisponibles();
    this.presencia.iniciar();
    // Navigation from outside the sidebar (dashboard cards, links) also opens the new page's parent.
    this.router.events?.subscribe((event) => {
      if (event instanceof NavigationEnd) this.expandirGrupoActivo();
    });
    // T4b (L16): own superadmin revocation drops the group without a new login. T8 (S6): the menu is read
    // again, since the API gives a superadmin no normal items.
    this.authService.perfilSesionCambiado$.subscribe(() => {
      this.setMenuGroups(this.gruposMenu);
      this.loadMenu();
      this.cdr.detectChanges();
    });
  }

  ngOnDestroy(): void {
    this.presencia.detener();
  }

  /** T8 (S6) by mode (superadmin-multisistema S4): Inicio of superadmin mode is its Panel; any normal system keeps "/". */
  get rutaInicio(): string {
    return this.authService.isModoSuperAdmin() ? RUTA_INICIO_SUPERADMIN : '/';
  }

  /** superadmin-multisistema S4: the selector marks the "Control" option apart from the normal systems. */
  readonly esOpcionSuperAdmin = esOpcionSuperAdmin;

  get enModoSuperAdmin(): boolean {
    return this.authService.isModoSuperAdmin();
  }

  get usuarioNombre(): string {
    return this.usuario?.SISU_NOMBRE || this.usuario?.SISU_CORREO || 'Usuario';
  }

  get usuarioInicial(): string {
    return this.usuarioNombre.charAt(0).toUpperCase();
  }

  get nombreSistema(): string {
    return this.authState.sistema()?.SIST_NOMBRE || 'Sistema de Gestión';
  }

  loadSistemasDisponibles(): void {
    const correo = this.usuario?.SISU_CORREO;
    if (!correo) {
      return;
    }

    this.authService.getSistemasByCorreo(correo).subscribe({
      next: sistemas => {
        this.sistemasDisponibles = sistemas || [];
        this.cdr.detectChanges();
      },
      error: () => {
        this.sistemasDisponibles = [];
        this.cdr.detectChanges();
      }
    });
  }

  cambiarSistema(idSistema: number): void {
    if (!idSistema || idSistema === this.sistemaSeleccionadoId) {
      return;
    }

    const idAnterior = this.sistemaSeleccionadoId;
    this.cambiandoSistema = true;
    this.authService.switchSistema(idSistema).subscribe({
      next: () => {
        this.cambiandoSistema = false;
        this.sistemaSeleccionadoId = idSistema;
        this.router.navigate([this.rutaInicio]).then(() => this.loadMenu());
        this.cdr.detectChanges();
      },
      error: () => {
        this.cambiandoSistema = false;
        this.sistemaSeleccionadoId = idAnterior;
        this.cdr.detectChanges();
      }
    });
  }

  // A click anywhere outside the system selector closes it; clicks on its button or panel keep their own handling.
  @HostListener('document:click', ['$event'])
  cerrarSelectorAlHacerClicFuera(event: MouseEvent): void {
    if (this.showSistemaDropdown() && !this.sistemaSwitch?.nativeElement.contains(event.target as Node)) {
      this.showSistemaDropdown.set(false);
    }
  }

  @HostListener('document:keydown.escape')
  cerrarSelectorConEscape(): void {
    if (!this.showSistemaDropdown()) return;
    this.showSistemaDropdown.set(false);
    this.sistemaTrigger?.nativeElement.focus();
  }

  toggleSidebar(): void {
    this.sidebarCollapsed = !this.sidebarCollapsed;
    localStorage.setItem('sidebarCollapsed', String(this.sidebarCollapsed));
  }

  loadMenu(): void {
    const idSistema = this.authState.sistemaId();
    if (!idSistema) {
      this.setMenuGroups([]);
      return;
    }

    forkJoin({
      permissions: this.authService.getUserMenu(),
      menuTree: this.authService.getGeneralMenuTree(idSistema)
    }).subscribe({
      next: ({ permissions, menuTree }: { permissions: MenuPermission[]; menuTree: any[] }) => {
        const permittedMenuIds = new Set((permissions || []).map((item) => item.MENU_ID));
        this.setMenuGroups(this.sidebarMenuService.buildMenuGroups(menuTree, permittedMenuIds));
        this.expandirGrupoActivo();
        this.cdr.detectChanges();
      },
      error: () => {
        this.setMenuGroups([]);
        this.cdr.detectChanges();
      }
    });
  }

  // Sections are computed once per menu load (not per change detection) and share the group objects.
  // F6: the superadmin group comes from the session flag, not from AUGE_MENU, so it is shown even when
  // the menu request fails; the route guard and the server check the flag again.
  // T8 (S6) by mode (superadmin-multisistema S4): superadmin mode sees only that group, never AUGE_MENU groups; a
  // normal system shows only its AUGE_MENU groups, also to a superadmin.
  private setMenuGroups(groups: MenuGroup[]): void {
    this.gruposMenu = groups;
    this.menuGroups = this.sidebarMenuService.gruposVisibles(groups, this.authService.isModoSuperAdmin());
    this.menuSections = this.sidebarMenuService.groupIntoSections(this.menuGroups);
  }

  lineIcon(group: MenuGroup): string {
    return this.sidebarMenuService.lineIcon(group.label);
  }

  // A loose option (Inicio) is its own group: it has no parent to show.
  isLooseItem(group: MenuGroup): boolean {
    return group.children.length === 1 && group.label === group.children[0].label;
  }


  toggleExpand(group: MenuGroup): void {
    group.expanded = !group.expanded;
  }

  // Screens add query params (e.g. /sui/integracion?aps=1020): compare the path only.
  isActive(path: string): boolean {
    return this.router.url.split('?')[0] === path;
  }

  // The parent of the selected option is highlighted too, so the user knows where they are.
  isGroupActive(group: MenuGroup): boolean {
    return group.children.some((item) => this.isActive(item.path));
  }

  // Opens the parent of the current page (after the menu loads and on every navigation); never collapses others.
  private expandirGrupoActivo(): void {
    for (const group of this.menuGroups) {
      if (this.isGroupActive(group)) group.expanded = true;
    }
  }

  // Top-bar breadcrumb: the parent group of the current option ('' outside the menu or for loose options).
  getBreadcrumb(): string {
    const group = this.menuGroups.find((g) => !this.isLooseItem(g) && this.isGroupActive(g));
    return group?.label ?? '';
  }

  getPageTitle(): string {
    const url = this.router.url.split('?')[0];
    switch (url) {
      case '/residuosGenerados': return 'Residuos Generados';
      case '/': return 'Inicio';
      case '/usuarios': return 'Gestión de Usuarios';
      case '/formularios': return 'Formularios';
      case '/cargaGenerica': return 'SUI 853 - Carga genérica desde Google Drive';
      case '/aps': return 'Configuración APS';
      case '/empresas': return 'Configuración Empresas';
      case '/asignacion-sistema': return 'Asignación de Sistemas';
      case '/menu-usuario': return 'Asignación de Menú';
      case '/seguridad': return 'Módulo de Seguridad';
      case '/roles': return 'Roles';
      case '/panel': return 'Panel';
      case '/logs-acceso': return 'Logs de Acceso';
      case '/auditoria': return 'Auditoría';
      case '/superadministradores': return 'Superadministradores';
      case '/llaves-api': return 'Llaves de API';
      case '/cambiar-clave': return 'Cambiar Contraseña';
      case '/documentacion': return 'Documentación';
      case '/sui-reversiones': return 'SUI Reversiones';
      case '/sui/dashboard': return 'Dashboard';
      case '/sui/resumen-formatos': return 'Resumen Formatos y Formularios';
      case '/reversion_auth': return 'Autorización Reversiones';
      case '/detautorizacion': return 'Detallado Autorización';
      case '/suministros/reversion': return 'Ejecutar Reversión';
      case '/suministros/historico': return 'Histórico Reversión';
      case '/sui/integracion': return 'Formatos y Formularios';
      case '/sui/cargue-complementario': return 'Cargue Complementario';
      case '/facturacion': return 'Detallado Facturación';
      case '/histCertificacion': return 'Historial de Certificación';
      case '/histProductividad': return 'Historial de Productividad';
      case '/rellenos': return 'Configuración de Rellenos';
      case '/validaciones': return 'Validaciones';
      case '/subcon': return 'Subsidios y Contribuciones';
      case '/productividad': return 'Ajuste Productividad';
      case '/suministros/descuento-costos': return 'Descuentos en Costos';
      case '/suministros/aprovechamiento': return 'Activar Aprovechamiento';
      case '/suministros/costo-poda': return 'Costo de Poda';
      case '/suministros/cargue-productividad': return 'Cargue Productividad';
      case '/proyecciones': return 'Crear Proyección';
      case '/proyecciones/linea-tiempo': return 'Proyecciones - Línea de Tiempo';
      case '/proyecciones/crecimiento': return 'Proyecciones - Crecimiento';
      case '/proyecciones/subcont': return 'Subsidios y Contribuciones';
      case '/proyecciones/ejecutar': return 'Proyectar';
      case '/reliquidacion/crear': return 'Reliquidación - Crear';
      case '/reliquidacion/cargue': return 'Reliquidación - Cargue';
      case '/reliquidacion/comparar-costo': return 'Reliquidación - Comparar Costo';
      case '/reliquidacion/comparar-tarifas': return 'Reliquidación - Comparar Tarifas';
      case '/reliquidacion/tarificador': return 'Reliquidación - Tarificador';
      case '/generales': return 'Información Generales';
      case '/gerencial/costos': return 'Detallado de Costos';
      case '/gerencial/sub-aporte': return 'Detallado Sub y Aportes';
      case '/gerencial/dashboard': return 'Dashboard';
      case '/gerencial/poda': return 'Costo de Poda';
      case '/gerencial/descuento-costos': return 'Act. Descuento Costos';
      case '/suministros/verificacion': return 'Verificación';
      case '/pgirs/resumen': return 'Informe PGIRS';
      case '/pgirs/informe-variables': return 'Resumen variables PGIRS';
      case '/pgirs/variables': return 'Variables PGIRS';
      case '/suministros/cargue-mensual': return 'Cargue Mensual';
      case '/suministros/cargue-semestral': return 'Cargue Semestral';
      case '/calculo': return 'Cálculo Tarifas';
      case '/costo-clus': return 'Detalle CLUS';
      case '/cra': return 'Índices CRA';
      case '/tarifas': return 'Detallado Tarifas';
      case '/tarifas-general': return 'Detallado Tarifas';
      case '/cft': return 'SUI 853 - CFT';
      case '/cssaprovechamiento': return 'SUI 853 - Estimación CSS';
      case '/crlus': return 'SUI 853 - CRLUS';
      case '/cbls': return 'SUI 853 - CBLS';
      case '/cblusMinimo': return 'SUI 853 - CBLUS MINIMO';
      case '/cblusMaximo': return 'SUI 853 - CBLUS MAXIMO';
      case '/cblus': return 'SUI 853 - CBLUS';
      case '/cbicsmaxmin': return 'SUI 853 - CBICS MINIMO Y MAXIMO';
      case '/crtsMinimo': return 'SUI 853 - CRTs Mínimo';
      case '/crtsMaximo': return 'SUI 853 - CRTs Máximo';
      case '/crt': return 'SUI 853 - CRT';
      case '/cvna': return 'SUI 853 - CVNA';
      case '/cva': return 'SUI 853 - CVA';
      case '/cdft': return 'SUI 853 - CDFT';
      case '/fac': return 'SUI 853 - FAC';
      case '/facturacionServicioAseo': return 'SUI 853 - Comercial';
      case '/cargueResiduos': return 'SUI 853 - Cargue Residuos';
      case '/informesGenerados': return 'SUI 853 - Cargue Facturación';
      case '/informesGeneradosMes': return 'SUI 853 - Cargue Facturación Mes';
      default: return '';
    }
  }
}
