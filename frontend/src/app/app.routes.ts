import { Routes } from '@angular/router';
import { AuthGuard } from './guards/auth.guard';
import { SuperAdminGuard } from './guards/super-admin.guard';
import { SuperAdminExclusivoGuard } from './guards/super-admin-exclusivo.guard';
import { LoginComponent } from './components/auth/login/login.component';
import { ChangePassComponent } from './components/auth/change-pass/change-pass.component';
import { LayoutComponent } from './components/layout/layout.component';
import { DashboardComponent } from './components/dashboard/dashboard.component';
import { UsuariosComponent } from './components/usuarios/usuarios.component';
import { ApsxUsuarioComponent } from './components/usuarios/apsx-usuario/apsx-usuario.component';
import { AsignacionSistemaComponent } from './components/usuarios/asignacion-sistema/asignacion-sistema.component';
import { MenuxUsuarioComponent } from './components/usuarios/menux-usuario/menux-usuario.component';
import { ApsConfigComponent } from './components/aps-config/aps-config.component';
import { EmpresasConfigComponent } from './components/empresas/empresas-config.component';
import { ApsEmpresaComponent } from './components/sui853-configuracion/aps-empresa.component';
import { ApsDocumentosComponent } from './components/sui853-configuracion/aps-documentos.component';
import { ResiduosGeneradosComponent } from './components/sui853-configuracion/residuos-generados.component';
import { InformesGeneradosComponent } from './components/sui853-configuracion/informes-generados.component';
import { InformesGeneradosMesComponent } from './components/sui853-configuracion/informes-generados-mes.component';
import { DetalleTarifasComponent } from './components/tarifas/detalle-tarifas.component';
import { DetalleTarifasGenComponent } from './components/tarifas/detalle-tarifas-gen.component';
import { HistorialCertificacionComponent } from './components/tarifas/historial-certificacion.component';
import { HistorialProductividadComponent } from './components/tarifas/historial-productividad.component';
import { AutorizacionReversionesComponent } from './components/reversiones/autorizacion-reversiones.component';
import { DetalladoAutorizacionComponent } from './components/reversiones/detallado-autorizacion.component';
import { EjecutarReversionComponent } from './components/suministros/ejecutar-reversion.component';
import { HistoricoReversionComponent } from './components/suministros/historico-reversion.component';
import { SuiReversionesComponent } from './components/sui-reversiones/sui-reversiones.component';
import { SuiDashboardComponent } from './components/sui-dashboard/sui-dashboard.component';
import { SuiResumenFormatosComponent } from './components/sui-resumen-formatos/sui-resumen-formatos.component';
import { SuiIntegracionPageComponent } from './components/sui-integracion/sui-integracion-page.component';
import { SuiCargueComplementarioComponent } from './components/sui-cargue-complementario/sui-cargue-complementario.component';
import { FacturacionPageComponent } from './components/facturacion/facturacion-page.component';
import { RellenosConfigPageComponent } from './components/rellenos/rellenos-config-page.component';
import { ValidacionesPageComponent } from './components/validaciones/validaciones-page.component';
import { SubContPageComponent } from './components/subcont/subcont-page.component';
import { ProyeccionesPageComponent } from './components/proyecciones/proyecciones-page.component';
import { LineaTiempoPageComponent } from './components/proyecciones/linea-tiempo-page.component';
import { CrecimientoPageComponent } from './components/proyecciones/crecimiento-page.component';
import { SubcontProyPageComponent } from './components/proyecciones/subcont-proy-page.component';
import { EjecutarPageComponent } from './components/proyecciones/ejecutar-page.component';
import { ReliqCrearComponent } from './components/reliquidacion/reliq-crear.component';
import { ReliqCargueComponent } from './components/reliquidacion/reliq-cargue.component';
import { ReliqCompararCostoComponent } from './components/reliquidacion/reliq-comparar-costo.component';
import { ReliqCompararTarifasComponent } from './components/reliquidacion/reliq-comparar-tarifas.component';
import { ReliqTarificadorComponent } from './components/reliquidacion/reliq-tarificador.component';
import { InformeProyeccionesComponent } from './components/infogenerales/informe-proyecciones.component';
import { DetalleCostosComponent } from './components/infogerenciales/detalle-costos.component';
import { DetalleSubAporteComponent } from './components/infogerenciales/detalle-sub-aporte.component';
import { DashboardGerencialComponent } from './components/infogerenciales/dashboard-gerencial.component';
import { CostoPodaComponent } from './components/infogerenciales/costo-poda.component';
import { DescuentoCostosComponent } from './components/infogerenciales/descuento-costos.component';
import { VerificacionApsComponent } from './components/infogerenciales/verificacion-aps.component';
import { PgirsResumenComponent } from './components/pgirs/pgirs-resumen.component';
import { PgirsInformeVariablesComponent } from './components/pgirs/pgirs-informe-variables.component';
import { PgirsVariablesComponent } from './components/pgirs/pgirs-variables.component';
import { IndicesCraComponent } from './components/cra/indices-cra.component';
import { AjusteProductividadComponent } from './components/productividad/ajuste-productividad.component';
import { DescuentosCostosComponent } from './components/suministros/descuentos-costos.component';
import { AprovechamientoComponent } from './components/aprovechamiento/aprovechamiento.component';
import { CostoPodaComponent as SuministrosCostoPodaComponent } from './components/suministros/costo-poda.component';
import { CargueProductividadComponent } from './components/suministros/cargue-productividad.component';
import { CargueMensualComponent } from './components/suministros/cargue-mensual/cargue-mensual.component';
import { CargueSemestralComponent } from './components/suministros/cargue-semestral/cargue-semestral.component';

export const routes: Routes = [
  { path: 'login', component: LoginComponent },
  {
    path: '',
    component: LayoutComponent,
    canActivate: [AuthGuard],
    // odd/tasks/seguridad.md T8 (S6), by mode since superadmin-multisistema S4: in superadmin mode only the
    // Superadministrador section (and the own password change) opens; any other child URL redirects to /panel.
    canActivateChild: [SuperAdminExclusivoGuard],
    children: [
      { path: '', component: DashboardComponent },
      { path: 'cambiar-clave', component: ChangePassComponent },
      { path: 'documentacion', loadComponent: () => import('./components/documentacion/documentacion-page.component').then(m => m.DocumentacionPageComponent) },
      { path: 'usuarios', component: UsuariosComponent },
      { path: 'aps-usuario', component: ApsxUsuarioComponent },
      { path: 'asignacion-sistema', component: AsignacionSistemaComponent },
      { path: 'menu-usuario', component: MenuxUsuarioComponent },
      // F2 Módulo de Seguridad (odd/tasks/seguridad.md T9, S2/S6): Superadministrador section, superadmin only; the API
      // also answers 403 to anyone else (admins included).
      { path: 'seguridad', canActivate: [SuperAdminGuard], loadComponent: () => import('./components/seguridad/modulo-seguridad.component').then(m => m.ModuloSeguridadComponent) },
      // F1 Roles (odd/tasks/roles.md T4): protected like /usuarios; the API only answers admins (menu 204, 403 otherwise).
      { path: 'roles', loadComponent: () => import('./components/roles/roles.component').then(m => m.RolesComponent) },
      // superadmin-panel (S1, S5): usage dashboard, landing page of Superadministrador; superadmin only, also checked by the API (403).
      { path: 'panel', canActivate: [SuperAdminGuard], loadComponent: () => import('./components/superadmin-panel/superadmin-panel.component').then(m => m.SuperadminPanelComponent) },
      // F4 Logs de acceso: superadmin only (session flag, not AUGE_MENU); the API also answers 403 to anyone else.
      { path: 'logs-acceso', canActivate: [SuperAdminGuard], loadComponent: () => import('./components/logs-acceso/logs-acceso.component').then(m => m.LogsAccesoComponent) },
      // F5 Auditoría and F6 grant/revoke screen (RF-F6-3): superadmin only, also checked by the API (403).
      { path: 'auditoria', canActivate: [SuperAdminGuard], loadComponent: () => import('./components/auditoria/auditoria.component').then(m => m.AuditoriaComponent) },
      { path: 'superadministradores', canActivate: [SuperAdminGuard], loadComponent: () => import('./components/superadmin-perfil/superadmin-perfil.component').then(m => m.SuperAdminPerfilComponent) },
      // odd/tasks/apikeys.md T4 (S1, S9): API keys of APItarifasOCI; superadmin only, also checked by the API (403).
      { path: 'llaves-api', canActivate: [SuperAdminGuard], loadComponent: () => import('./components/llaves-api/llaves-api.component').then(m => m.LlavesApiComponent) },
      { path: 'aps', component: ApsConfigComponent },
      { path: 'empresas', component: EmpresasConfigComponent },
      { path: 'formularios', loadComponent: () => import('./components/sui853-configuracion/formularios.component').then(m => m.FormulariosComponent) },
      { path: 'cargaGenerica', canActivate: [AuthGuard], loadComponent: () => import('./components/sui853-configuracion/carga-generica.component').then(m => m.CargaGenericaComponent) },
      { path: 'apsEmpresa', component: ApsEmpresaComponent },
      { path: 'apsDocumentos', component: ApsDocumentosComponent },
      { path: 'residuosGenerados', component: ResiduosGeneradosComponent },
      { path: 'cargueResiduos', loadComponent: () => import('./components/sui853-configuracion/cargue-residuos.component').then(m => m.CargueResiduosComponent) },
      { path: 'informesGenerados', component: InformesGeneradosComponent },
      { path: 'informesGeneradosMes', component: InformesGeneradosMesComponent },
      {
        path: 'calculo',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/costos/costos-calculo-page.component').then((m) => m.CostosCalculoPageComponent)
      },
      {
        path: 'costo-clus',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/costos/costo-clus.component').then((m) => m.CostoClusComponent)
      },
      { path: 'tarifas', component: DetalleTarifasComponent },
      { path: 'tarifas-general', component: DetalleTarifasGenComponent },
      { path: 'histCertificacion', component: HistorialCertificacionComponent },
      { path: 'histProductividad', component: HistorialProductividadComponent },
      { path: 'reversion_auth', component: AutorizacionReversionesComponent },
      { path: 'detautorizacion', component: DetalladoAutorizacionComponent },
      { path: 'suministros/reversion', component: EjecutarReversionComponent },
      { path: 'suministros/historico', component: HistoricoReversionComponent },
      { path: 'sui-reversiones', component: SuiReversionesComponent },
      { path: 'sui/dashboard', component: SuiDashboardComponent },
      { path: 'sui/resumen-formatos', component: SuiResumenFormatosComponent },
      { path: 'sui/integracion', component: SuiIntegracionPageComponent },
      { path: 'sui/cargue-complementario', component: SuiCargueComplementarioComponent },
      { path: 'facturacion', component: FacturacionPageComponent },
      { path: 'rellenos', component: RellenosConfigPageComponent },
      { path: 'validaciones', component: ValidacionesPageComponent },
      { path: 'subcon', component: SubContPageComponent },
      { path: 'proyecciones', component: ProyeccionesPageComponent },
      { path: 'proyecciones/linea-tiempo', component: LineaTiempoPageComponent },
      { path: 'proyecciones/crecimiento', component: CrecimientoPageComponent },
      { path: 'proyecciones/subcont', component: SubcontProyPageComponent },
      { path: 'proyecciones/ejecutar', component: EjecutarPageComponent },
      { path: 'reliquidacion/crear', component: ReliqCrearComponent },
      { path: 'reliquidacion/cargue', component: ReliqCargueComponent },
      { path: 'reliquidacion/comparar-costo', component: ReliqCompararCostoComponent },
      { path: 'reliquidacion/comparar-tarifas', component: ReliqCompararTarifasComponent },
      { path: 'reliquidacion/tarificador', component: ReliqTarificadorComponent },
      { path: 'generales', component: InformeProyeccionesComponent },
      { path: 'gerencial/costos', component: DetalleCostosComponent },
      { path: 'gerencial/sub-aporte', component: DetalleSubAporteComponent },
      { path: 'gerencial/dashboard', component: DashboardGerencialComponent },
      { path: 'gerencial/poda', component: CostoPodaComponent },
      { path: 'gerencial/descuento-costos', component: DescuentoCostosComponent },
      { path: 'suministros/verificacion', component: VerificacionApsComponent },
      { path: 'pgirs/resumen', component: PgirsResumenComponent },
      { path: 'pgirs/informe-variables', component: PgirsInformeVariablesComponent },
      { path: 'pgirs/variables', component: PgirsVariablesComponent },
      { path: 'cra', component: IndicesCraComponent },
      { path: 'productividad', component: AjusteProductividadComponent },
      { path: 'suministros/descuento-costos', component: DescuentosCostosComponent },
      { path: 'suministros/aprovechamiento', component: AprovechamientoComponent },
      { path: 'suministros/costo-poda', component: SuministrosCostoPodaComponent },
      { path: 'suministros/cargue-productividad', component: CargueProductividadComponent },
      { path: 'suministros/cargue-mensual', component: CargueMensualComponent },
      { path: 'suministros/cargue-semestral', component: CargueSemestralComponent },
      {
        path: 'fac',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-fac/sui853-fac.component').then((m) => m.Sui853FacComponent)
      },
      {
        path: 'facturacionServicioAseo',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-comercial/sui853-comercial.component').then((m) => m.Sui853ComercialComponent)
      },
      {
        path: 'cft',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/cft-page.component').then((m) => m.CftPageComponent)
      },
      {
        path: 'cssaprovechamiento',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/css-aprovechamiento-page.component').then((m) => m.CssAprovechamientoPageComponent)
      },
      {
        path: 'crlus',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/crlus-page.component').then((m) => m.CrlusPageComponent)
      },
      {
        path: 'cbls',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/cbls-page.component').then((m) => m.CblsPageComponent)
      },
      {
        path: 'cblusMinimo',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/cblus-minimo-page.component').then((m) => m.CblusMinimoPageComponent)
      },
      {
        path: 'cblusMaximo',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/cblus-maximo-page.component').then((m) => m.CblusMaximoPageComponent)
      },
      {
        path: 'cblus',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/cblus-page.component').then((m) => m.CblusPageComponent)
      },
      {
        path: 'cbicsmaxmin',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/cbics-maxmin-page.component').then((m) => m.CbicsMaxminPageComponent)
      },
      {
        path: 'crtsMinimo',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/crts-minimo-page.component').then((m) => m.CrtsMinimoPageComponent)
      },
      {
        path: 'crtsMaximo',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/crts-maximo-page.component').then((m) => m.CrtsMaximoPageComponent)
      },
      {
        path: 'crt',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/crt-page.component').then((m) => m.CrtPageComponent)
      },
      {
        path: 'cvna',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/cvna-page.component').then((m) => m.CvnaPageComponent)
      },
      {
        path: 'cva',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/cva-page.component').then((m) => m.CvaPageComponent)
      },
      {
        path: 'cdft',
        canActivate: [AuthGuard],
        loadComponent: () => import('./components/sui853-cft/cdft-page.component').then((m) => m.CdftPageComponent)
      }
    ]
  },
  { path: '**', redirectTo: '' }
];
