import { Component, OnInit, ViewChild } from '@angular/core';
import { MatTableDataSource } from '@angular/material/table';
import { MatPaginator } from '@angular/material/paginator';
import { MatSort } from '@angular/material/sort';
import { MatDialog } from '@angular/material/dialog';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ResourcesService } from './resources.service';
import { Resource, Category, Location } from '../../core/models/models';
import { CategoriesService } from '../categories/categories.service';
import { LocationsService } from '../locations/locations.service';
import { DirigentesService, Dirigente } from '../dirigentes/dirigentes.service';
import { catchError, forkJoin, of } from 'rxjs';
import { ResourceFormComponent } from './resource-form.component';
import { BulkImportDialogComponent } from '../../shared/bulk-import-dialog.component';
import { ConfirmDialog } from '../../shared/confirm-dialog.component';

@Component({
  standalone: false,
  selector: 'app-resources',
  templateUrl: './resources.component.html',
})
export class ResourcesComponent implements OnInit {
  displayedColumns = ['code', 'name', 'category', 'location', 'responsible', 'physicalCondition', 'administrativeStatus', 'actions'];
  dataSource = new MatTableDataSource<any>();
  categories: Category[] = [];
  locations: Location[] = [];
  dirigentes: Dirigente[] = [];
  dirigenteMap = new Map<string, string>();
  search = '';
  selectedCategory = '';
  selectedStatus = '';

  @ViewChild(MatPaginator) paginator!: MatPaginator;
  @ViewChild(MatSort) sort!: MatSort;

  constructor(
    private service: ResourcesService,
    private categoriesService: CategoriesService,
    private locationsService: LocationsService,
    private dirigentesService: DirigentesService,
    private dialog: MatDialog,
    private snackBar: MatSnackBar,
  ) {}

  ngOnInit() {
    this.dataSource.filterPredicate = (data: any) => {
      const term = this.search.trim().toLowerCase();
      const name = (data.name ?? '').toLowerCase();
      const code = (data.code ?? '').toLowerCase();
      const matchSearch = !term || name.includes(term) || code.includes(term);
      const matchCat = !this.selectedCategory || data.categoryId === +this.selectedCategory;
      const matchStatus = !this.selectedStatus || data.administrativeStatus === this.selectedStatus;
      return matchSearch && matchCat && matchStatus;
    };

    forkJoin({
      categories: this.categoriesService.getAll().pipe(catchError(() => of([]))),
      locations: this.locationsService.getAll().pipe(catchError(() => of([]))),
      dirigentes: this.dirigentesService.getAll().pipe(catchError(() => of([]))),
    }).subscribe(({ categories, locations, dirigentes }) => {
      this.categories = categories || [];
      this.locations = locations || [];
      this.dirigentes = dirigentes || [];
      this.dirigenteMap.clear();
      for (const d of this.dirigentes) {
        this.dirigenteMap.set(d.id.toString(), `${d.nombres} ${d.apellidos}`);
      }
      this.load();
    });
  }

  load() {
    this.service.getAll().subscribe({
      next: (res: any[]) => {
        const mapped = (res || []).map((r) => ({
          ...r,
          responsibleName: r.currentResponsibleId && this.dirigenteMap.has(r.currentResponsibleId)
            ? this.dirigenteMap.get(r.currentResponsibleId)
            : (r.currentResponsibleId ? `ID: ${r.currentResponsibleId}` : 'Sin Custodio')
        }));
        this.dataSource.data = mapped;
        this.dataSource.paginator = this.paginator;
        this.dataSource.sort = this.sort;
      },
      error: (err) => {
        this.snackBar.open(err?.error?.message || 'Error al cargar los recursos', 'Cerrar', { duration: 4000 });
      },
    });
  }

  applyFilter() {
    this.dataSource.filter = JSON.stringify({
      s: this.search,
      c: this.selectedCategory,
      st: this.selectedStatus,
    });
  }

  openForm(resource?: Resource) {
    this.dialog.open(ResourceFormComponent, {
      width: '640px',
      data: { resource, categories: this.categories, locations: this.locations, dirigentes: this.dirigentes },
    }).afterClosed().subscribe((result) => {
      if (result) this.load();
    });
  }

  openImportDialog() {
    this.dialog.open(BulkImportDialogComponent, {
      width: '550px',
      data: {
        title: 'Carga Masiva de Recursos',
        importUrl: '/api/Resources/import',
        templateUrl: '/api/Resources/template',
        templateFileName: 'Plantilla_Importacion_Recursos.csv'
      }
    }).afterClosed().subscribe((result) => {
      if (result) this.load();
    });
  }

  delete(id: number) {
    this.dialog.open(ConfirmDialog, { data: { title: 'Eliminar recurso', message: '¿Eliminar este recurso?' } })
      .afterClosed().subscribe((result) => {
        if (!result) return;
        this.service.delete(id).subscribe({
          next: () => {
            this.snackBar.open('Recurso eliminado', 'Cerrar', { duration: 3000 });
            this.load();
          },
          error: (err) => {
            this.snackBar.open(err?.error?.message || 'Error al eliminar el recurso', 'Cerrar', { duration: 4000 });
          },
        });
      });
  }
}
