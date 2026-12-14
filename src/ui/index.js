import React from 'react';
import * as DialogPrimitive from '@radix-ui/react-dialog';
import * as DropdownMenuPrimitive from '@radix-ui/react-dropdown-menu';
import * as TabsPrimitive from '@radix-ui/react-tabs';
import * as TooltipPrimitive from '@radix-ui/react-tooltip';
import * as PopoverPrimitive from '@radix-ui/react-popover';
import toast from 'react-hot-toast';

export const Button = ({ variant = 'default', className = '', type = 'button', ...props }) => {
    const base = 'inline-flex items-center justify-center gap-1.5 rounded-[var(--sd-radius-sm)] px-3 py-1.5 text-xs font-semibold transition-colors focus:outline-none focus:ring-2 focus:ring-sync/50 disabled:opacity-50';
    const variants = {
        default: 'bg-[var(--sd-accent)] text-[var(--sd-accent-ink)] hover:opacity-90',
        outline: 'border border-[var(--sd-border-subtle)] bg-[var(--sd-bg-surface)] text-[var(--sd-text-primary)] hover:bg-[var(--sd-bg-elevated)]',
        ghost: 'text-[var(--sd-text-secondary)] hover:bg-[var(--sd-bg-elevated)]',
    };
    return <button type={type} className={`${base} ${variants[variant] || variants.default} ${className}`} {...props} />;
};

export const Dialog = DialogPrimitive.Root;
export const DialogTrigger = DialogPrimitive.Trigger;
export const DialogContent = ({ className = '', children, ...props }) => (
    <DialogPrimitive.Portal>
        <DialogPrimitive.Overlay className="fixed inset-0 z-50 bg-black/40 backdrop-blur-sm" />
        <DialogPrimitive.Content
            className={`fixed left-1/2 top-1/2 z-50 w-full max-w-lg -translate-x-1/2 -translate-y-1/2 rounded-[var(--sd-radius-md)] border border-[var(--sd-border-subtle)] bg-[var(--sd-bg-surface)] p-5 shadow-xl ${className}`}
            {...props}
        >
            {children}
        </DialogPrimitive.Content>
    </DialogPrimitive.Portal>
);

export const DropdownMenu = DropdownMenuPrimitive.Root;
export const DropdownMenuTrigger = DropdownMenuPrimitive.Trigger;
export const DropdownMenuContent = DropdownMenuPrimitive.Content;
export const DropdownMenuItem = DropdownMenuPrimitive.Item;

export const Tabs = TabsPrimitive.Root;
export const TabsList = TabsPrimitive.List;
export const TabsTrigger = TabsPrimitive.Trigger;
export const TabsContent = TabsPrimitive.Content;

export const TooltipProvider = TooltipPrimitive.Provider;
export const Tooltip = TooltipPrimitive.Root;
export const TooltipTrigger = TooltipPrimitive.Trigger;
export const TooltipContent = TooltipPrimitive.Content;

export const Popover = PopoverPrimitive.Root;
export const PopoverTrigger = PopoverPrimitive.Trigger;
export const PopoverContent = PopoverPrimitive.Content;

export const Toast = toast;
