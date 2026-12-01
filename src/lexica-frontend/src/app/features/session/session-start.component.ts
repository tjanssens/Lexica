import { Component, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { ApiService, SetDto } from '../../core/services/api.service';
import { LoadingComponent } from '../../shared/components/loading.component';
import { directionLabels, isSubject, languageIcon } from '../../shared/utils/language';

@Component({
  selector: 'app-session-start',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, LoadingComponent],
  template: `
    <div class="page">
      <header class="page-header">
        <a [routerLink]="backLink" class="back-btn"><i class="fa-solid fa-arrow-left"></i></a>
        <h1>Sessie starten</h1>
      </header>

      <div class="content">
        @if (loadingSets) {
          <app-loading message="Sets laden..."></app-loading>
        } @else {
        @if (showEmptyNotice) {
          <div class="empty-notice">
            <i class="fa-solid fa-circle-check"></i>
            Geen woorden die je nog nooit juist had &mdash; goed bezig!
          </div>
        }
        <button type="button" class="explain-btn" (click)="showExplainer = true">
          <i class="fa-solid fa-circle-play"></i>
          <span><strong>Hoe kiest Lexica je woordjes?</strong><small>Bekijk de uitleg (1 min 47)</small></span>
        </button>
        <h2>Kies set(s)</h2>
        <div class="group-select">
          @for (set of sets; track set.id) {
            <label class="group-option" [class.selected]="selectedSetIds.has(set.id)">
              <input type="checkbox"
                [checked]="selectedSetIds.has(set.id)"
                (change)="toggleSet(set.id)" />
              <span class="group-lang"><i class="fa-solid" [ngClass]="langIcon(set.language)"></i></span>
              <div class="group-info">
                <strong>{{ set.name }}</strong>
                <span>{{ set.wordCount }} woorden</span>
              </div>
            </label>
          } @empty {
            <p class="empty">Geen sets gevonden. <a routerLink="/sets/new">Maak er een aan.</a></p>
          }
        </div>

        <h2>Modus</h2>
        <div class="mode-grid">
          <button type="button" class="mode-card" [class.selected]="mode === 'quick'" (click)="mode = 'quick'">
            <span class="mode-icon mode-icon-quick"><i class="fa-solid fa-bolt"></i></span>
            <strong>Snel</strong>
            <span class="mode-desc">Eén passage door alle woorden — fouten komen niet meer terug.</span>
          </button>
          <button type="button" class="mode-card" [class.selected]="mode === 'intensive'" (click)="mode = 'intensive'">
            <span class="mode-icon mode-icon-intensive"><i class="fa-solid fa-bullseye"></i></span>
            <strong>Intensief</strong>
            <span class="mode-desc">Woorden komen terug tot je ze allemaal kent.</span>
          </button>
        </div>

        <div class="settings">
          <div class="setting">
            <label>Richting</label>
            <select [(ngModel)]="direction">
              <option value="NlToTarget">{{ directionText.NlToTarget }}</option>
              <option value="TargetToNl">{{ directionText.TargetToNl }}</option>
            </select>
          </div>

          <div class="setting">
            <label>Sessiegrootte</label>
            <input type="range" min="5" max="50" step="5" [(ngModel)]="sessionSize" />
            <span class="range-value">{{ sessionSize }}</span>
          </div>

          <label class="setting toggle">
            <span>
              Alleen woorden die ik nog nooit juist had
              <small>Nieuwe woorden en woorden die je telkens fout had.</small>
            </span>
            <input type="checkbox" [(ngModel)]="onlyNeverCorrect" />
            <span class="switch"></span>
          </label>
        </div>

        <button class="start-btn"
          [disabled]="selectedSetIds.size === 0 || loading"
          (click)="startSession()">
          {{ loading ? 'Laden...' : 'Start sessie' }}
        </button>
        }
      </div>
    </div>
    @if (showExplainer) {
      <div class="video-backdrop" (click)="showExplainer = false">
        <div class="video-modal" (click)="$event.stopPropagation()">
          <button type="button" class="video-close" (click)="showExplainer = false" aria-label="Sluiten"><i class="fa-solid fa-xmark"></i></button>
          <video src="assets/videos/uitleg-studeren.mp4" poster="assets/videos/uitleg-studeren-poster.jpg"
                 controls autoplay playsinline preload="metadata"></video>
        </div>
      </div>
    }
  `,
  styles: [`
    .page { min-height: 100vh; background: #f5f5f5; }

    .page-header {
      background: linear-gradient(135deg, #1a1a2e, #0f3460);
      color: white;
      padding: 1rem 1.5rem;
      display: flex;
      align-items: center;
      gap: 1rem;
    }

    .back-btn { color: white; text-decoration: none; font-size: 1.5rem; }
    h1 { flex: 1; font-size: 1.25rem; margin: 0; }

    .content { padding: 1.5rem; max-width: 500px; margin: 0 auto; }

    h2 { font-size: 1rem; margin: 0 0 0.75rem; color: #333; }

    .group-select { margin-bottom: 1.5rem; }

    .group-option {
      display: flex;
      align-items: center;
      gap: 0.75rem;
      background: white;
      border: 2px solid #e0e0e0;
      border-radius: 10px;
      padding: 0.85rem 1rem;
      margin-bottom: 0.5rem;
      cursor: pointer;
      transition: border-color 0.2s;

      input { display: none; }
      &.selected { border-color: #0f3460; background: #f0f4ff; }
    }

    .group-lang { font-size: 1.3rem; }
    .group-info {
      display: flex; flex-direction: column;
      strong { font-size: 0.9rem; color: #1a1a2e; }
      span { font-size: 0.8rem; color: #888; }
    }

    .mode-grid {
      display: grid; grid-template-columns: 1fr 1fr; gap: 0.75rem;
      margin-bottom: 1.5rem;
    }

    .mode-card {
      display: flex; flex-direction: column; align-items: center; text-align: center;
      gap: 0.5rem; padding: 1rem 0.75rem;
      background: white; border: 2px solid #e0e0e0; border-radius: 12px;
      cursor: pointer; font-family: inherit; transition: border-color 0.2s, transform 0.15s;
      &:hover:not(.selected) { border-color: #c0c0c0; }
      &.selected { border-color: #0f3460; background: #f0f4ff; }
      strong { font-size: 0.95rem; color: #1a1a2e; }
    }

    .mode-icon {
      width: 44px; height: 44px; border-radius: 50%;
      display: flex; align-items: center; justify-content: center;
      font-size: 1.25rem; color: white;
    }
    .mode-icon-quick { background: linear-gradient(135deg, #f59e0b, #d97706); }
    .mode-icon-intensive { background: linear-gradient(135deg, #0f3460, #1a1a2e); }

    .mode-desc { font-size: 0.75rem; color: #666; line-height: 1.3; }

    .settings { margin-bottom: 1.5rem; }

    .setting {
      margin-bottom: 1rem;
      label { display: block; font-size: 0.85rem; font-weight: 600; color: #333; margin-bottom: 0.4rem; }
      select {
        width: 100%; padding: 0.75rem; border: 2px solid #e0e0e0;
        border-radius: 8px; font-size: 1rem; background: white;
      }
    }

    input[type="range"] { width: calc(100% - 3rem); vertical-align: middle; }
    .range-value { font-weight: 600; color: #0f3460; margin-left: 0.5rem; }

    .toggle {
      display: flex; align-items: center; gap: 0.75rem; cursor: pointer;
      span:first-child {
        flex: 1; font-size: 0.85rem; font-weight: 600; color: #333;
        small { display: block; font-weight: 400; font-size: 0.75rem; color: #888; margin-top: 0.15rem; }
      }
      input { display: none; }
      .switch {
        position: relative; flex-shrink: 0; width: 44px; height: 24px;
        background: #ccc; border-radius: 12px; transition: background 0.2s;
        &::after {
          content: ''; position: absolute; top: 2px; left: 2px;
          width: 20px; height: 20px; border-radius: 50%; background: white;
          transition: transform 0.2s;
        }
      }
      input:checked + .switch { background: #0f3460; }
      input:checked + .switch::after { transform: translateX(20px); }
    }

    .explain-btn {
      width: 100%; display: flex; align-items: center; gap: 0.75rem; text-align: left;
      margin-bottom: 1.25rem; padding: 0.85rem 1rem; border: none; border-radius: 12px;
      background: linear-gradient(135deg, #1a1a2e, #0f3460); color: white; cursor: pointer;
      i { font-size: 1.9rem; color: #f59e0b; }
      span { display: flex; flex-direction: column; }
      small { opacity: 0.75; font-size: 0.8rem; margin-top: 2px; }
    }
    .video-backdrop {
      position: fixed; inset: 0; z-index: 1000; background: rgba(0,0,0,0.85);
      display: flex; align-items: center; justify-content: center; padding: 1rem;
    }
    .video-modal { position: relative; height: min(90vh, 900px); aspect-ratio: 9 / 16; max-width: 100%; }
    .video-modal video { width: 100%; height: 100%; border-radius: 14px; background: #000; object-fit: contain; }
    .video-close {
      position: absolute; top: -0.5rem; right: -0.5rem; z-index: 1; width: 40px; height: 40px;
      border-radius: 50%; border: none; background: white; color: #1a1a2e; font-size: 1.2rem; cursor: pointer;
    }

    .empty-notice {
      display: flex; align-items: center; gap: 0.6rem;
      background: #eafaf1; border: 1px solid #b7e4c7; color: #1b7a43;
      border-radius: 10px; padding: 0.85rem 1rem; margin-bottom: 1.25rem;
      font-size: 0.9rem; font-weight: 600;
    }

    .start-btn {
      width: 100%;
      padding: 1rem;
      background: linear-gradient(135deg, #0f3460, #1a1a2e);
      color: white;
      border: none;
      border-radius: 12px;
      font-size: 1.1rem;
      font-weight: 700;
      cursor: pointer;
      transition: transform 0.2s;
      &:hover:not(:disabled) { transform: scale(1.02); }
      &:disabled { opacity: 0.5; cursor: not-allowed; }
    }

    .empty { color: #888; text-align: center; padding: 1rem; a { color: #0f3460; text-decoration: none; font-weight: 600; } }
  `]
})
export class SessionStartComponent implements OnInit {
  sets: SetDto[] = [];
  selectedSetIds = new Set<string>();
  direction = 'TargetToNl';
  sessionSize = 20;
  mode: 'quick' | 'intensive' = 'intensive';
  onlyNeverCorrect = false;
  showExplainer = false;
  showEmptyNotice = false;
  loadingSets = true;
  loading = false;
  langIcon = languageIcon;

  /** Richtinglabels: "Term → Definitie" als enkel vakken (bv. Biologie) gekozen zijn. */
  get directionText() {
    const chosen = this.sets.filter(s => this.selectedSetIds.has(s.id));
    return directionLabels(chosen.length > 0 && chosen.every(s => isSubject(s.language)));
  }
  backLink: string[] = ['/'];

  constructor(
    private api: ApiService,
    private router: Router,
    private route: ActivatedRoute
  ) {}

  ngOnInit() {
    const saved = localStorage.getItem('session_prefs');
    if (saved) {
      const prefs = JSON.parse(saved);
      this.direction = prefs.direction ?? this.direction;
      this.sessionSize = prefs.sessionSize ?? this.sessionSize;
      this.mode = prefs.mode ?? this.mode;
      this.onlyNeverCorrect = prefs.onlyNeverCorrect ?? this.onlyNeverCorrect;
    }
    // Toon melding wanneer play terugkeert met een lege "nooit-juist"-selectie
    this.showEmptyNotice = history.state?.emptyNeverCorrect === true;
    if (this.showEmptyNotice) {
      // Wis de state zodat de melding niet terugkeert na een refresh
      history.replaceState({ ...history.state, emptyNeverCorrect: false }, '');
    }
    // Vanuit een set gestart (/session?set=<id>): die set staat al aangevinkt
    const presetId = this.route.snapshot.queryParamMap.get('set');
    if (presetId) this.backLink = ['/sets', presetId];
    this.api.getSets().subscribe(s => {
      this.sets = s;
      if (presetId && s.some(set => set.id === presetId)) {
        this.selectedSetIds.add(presetId);
        // Zet de gekozen set bovenaan zodat je meteen ziet wat er geselecteerd is
        this.sets = [...s.filter(set => set.id === presetId), ...s.filter(set => set.id !== presetId)];
      }
      this.loadingSets = false;
    });
  }

  toggleSet(id: string) {
    if (this.selectedSetIds.has(id)) this.selectedSetIds.delete(id);
    else this.selectedSetIds.add(id);
  }

  startSession() {
    this.loading = true;
    const setIds = Array.from(this.selectedSetIds);

    localStorage.setItem('session_prefs', JSON.stringify({
      direction: this.direction,
      sessionSize: this.sessionSize,
      mode: this.mode,
      onlyNeverCorrect: this.onlyNeverCorrect
    }));

    // Taal van de sessie (voor de animaties): alleen als alle gekozen sets dezelfde taal hebben
    const languages = new Set(this.sets.filter(s => this.selectedSetIds.has(s.id)).map(s => s.language));
    const language = languages.size === 1 ? Array.from(languages)[0] : null;

    // Store session config and navigate to play
    sessionStorage.setItem('session_config', JSON.stringify({
      setIds,
      language,
      direction: this.direction,
      sessionSize: this.sessionSize,
      mode: this.mode,
      onlyNeverCorrect: this.onlyNeverCorrect
    }));

    this.router.navigate(['/session/play']);
  }
}
