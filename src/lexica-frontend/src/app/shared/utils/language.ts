// Centrale lijst van ondersteunde talen.
// `value` komt overeen met de C#-enum `Language` (als string geserialiseerd).
// `label` is de Nederlandse weergavenaam, `icon` een FontAwesome-icoon.
export interface LanguageOption {
  value: string;
  label: string;
  icon: string;
  /**
   * Een vak (bv. Biologie) in plaats van een taal: de "vertaling" is dan een
   * definitie en de richtingen heten "Term → Definitie" i.p.v. "Doeltaal → NL".
   */
  subject?: boolean;
}

export const LANGUAGES: LanguageOption[] = [
  { value: 'Latin', label: 'Latijn', icon: 'fa-landmark' },
  { value: 'Greek', label: 'Grieks', icon: 'fa-scroll' },
  { value: 'English', label: 'Engels', icon: 'fa-mug-hot' },
  { value: 'French', label: 'Frans', icon: 'fa-archway' },
  { value: 'Biology', label: 'Biologie', icon: 'fa-dna', subject: true },
];

/** Geeft de Nederlandse weergavenaam voor een taalcode (valt terug op de code zelf). */
export function languageLabel(value: string | null | undefined): string {
  return LANGUAGES.find(l => l.value === value)?.label ?? value ?? '';
}

/** Geeft de FontAwesome-iconklasse voor een taalcode (valt terug op fa-scroll). */
export function languageIcon(value: string | null | undefined): string {
  return LANGUAGES.find(l => l.value === value)?.icon ?? 'fa-scroll';
}

/** True als de taalcode een vak is (term + definitie) in plaats van een taal. */
export function isSubject(value: string | null | undefined): boolean {
  return LANGUAGES.find(l => l.value === value)?.subject === true;
}

/** Naam van het "vertaling"-veld: "Definitie" voor een vak, anders "Vertaling". */
export function translationLabel(value: string | null | undefined): string {
  return isSubject(value) ? 'Definitie' : 'Vertaling';
}

/**
 * Labels voor de twee studierichtingen. NlToTarget toont de vertaling/definitie
 * en vraagt de term; TargetToNl toont de term en vraagt de vertaling/definitie.
 * `onlySubjects`: true als alle gekozen sets een vak zijn.
 */
export function directionLabels(onlySubjects: boolean): { NlToTarget: string; TargetToNl: string } {
  return onlySubjects
    ? { NlToTarget: 'Definitie \u2192 Term', TargetToNl: 'Term \u2192 Definitie' }
    : { NlToTarget: 'NL \u2192 Doeltaal', TargetToNl: 'Doeltaal \u2192 NL' };
}
