import { Component, inject } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { MatButtonModule } from '@angular/material/button';

export interface NavigationProtected {
  confirmNavigation(): boolean | Promise<boolean>;
}
export const unsavedChangesGuard: CanDeactivateFn<NavigationProtected> = (component) =>
  component.confirmNavigation();

@Component({
  selector: 'audit-unsaved-changes',
  imports: [MatDialogModule, MatButtonModule],
  template: `
    <h2 mat-dialog-title>Unsubmitted edits</h2>
    <mat-dialog-content>
      @if (allowSave) {
        <p>Keep editing, save a draft in this browser tab, or discard the edits before continuing.</p>
        <p>A tab draft expires after four hours and is not saved evidence. Recovery requires the same
          identity and current record revision, followed by fresh review. Closing this tab can remove it.</p>
      } @else {
        <p>Keep editing or discard the unsubmitted edits before continuing.</p>
      }
    </mat-dialog-content>
    <mat-dialog-actions
      ><button matButton (click)="dialog.close('keep')">Keep editing</button>
      @if (allowSave) { <button matButton (click)="dialog.close('save')">Save draft and continue</button> }
      <button matButton (click)="dialog.close('discard')">
        Discard edits and continue
      </button></mat-dialog-actions
    >
  `,
})
export class UnsavedChangesDialog {
  readonly dialog = inject(MatDialogRef<UnsavedChangesDialog>);
  readonly allowSave = inject<{ allowSave?: boolean }>(MAT_DIALOG_DATA, { optional: true })?.allowSave !== false;
}
