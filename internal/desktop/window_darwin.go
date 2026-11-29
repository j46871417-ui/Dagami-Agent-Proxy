package desktop

import (
	"runtime"
	"strings"
	"sync"
	"unicode/utf8"

	"github.com/ebitengine/purego"
	"github.com/ebitengine/purego/objc"
)

const macWidth, macHeight = 960, 640
const macListRowHeight = 32
const macListHeight = 256

type macPoint struct{ X, Y float64 }
type macSize struct{ Width, Height float64 }
type macRect struct {
	Origin macPoint
	Size   macSize
}

func rect(x, y, width, height float64) macRect {
	return macRect{macPoint{x, macHeight - y - height}, macSize{width, height}}
}

func init() { runtime.LockOSThread() }

func send(target objc.ID, selector string, args ...any) objc.ID {
	return target.Send(objc.RegisterName(selector), args...)
}

func cocoaClass(name string) objc.ID { return objc.ID(objc.GetClass(name)) }

func cocoaString(text string) objc.ID {
	return send(cocoaClass("NSString"), "stringWithUTF8String:", strings.ReplaceAll(text, "\x00", ""))
}

func cocoaNew(class string) objc.ID { return send(send(cocoaClass(class), "alloc"), "init") }

type cocoaWindow struct {
	app, window, root, delegate objc.ID
	listRows                    []objc.ID
	selectionLabel              objc.ID
	listItems, listKeys         []string
	listTitle                   string
	savedSelection              map[string]string
	selected                    int
	fields                      []objc.ID
	actions                     []button
	queue                       dispatchQueue
	dispatchMu                  sync.Mutex
	closed                      bool
	documentHeight              float64
}

func runWindow(ready func(window)) error {
	if _, err := purego.Dlopen("/System/Library/Frameworks/Cocoa.framework/Cocoa", purego.RTLD_GLOBAL|purego.RTLD_LAZY); err != nil {
		return err
	}
	pool := cocoaNew("NSAutoreleasePool")
	defer send(pool, "drain")
	w := &cocoaWindow{app: send(cocoaClass("NSApplication"), "sharedApplication")}
	class, err := objc.RegisterClass("DagamiDesktopDelegate", objc.GetClass("NSObject"), nil, nil, []objc.MethodDef{
		{Cmd: objc.RegisterName("dagamiSelect:"), Fn: func(_ objc.ID, _ objc.SEL, sender objc.ID) {
			w.selectRow(objc.Send[int](sender, objc.RegisterName("tag")))
		}},
		{Cmd: objc.RegisterName("dagamiClick:"), Fn: func(_ objc.ID, _ objc.SEL, sender objc.ID) { w.clicked(sender) }},
		{Cmd: objc.RegisterName("dagamiDispatch:"), Fn: func(_ objc.ID, _ objc.SEL, _ objc.ID) { w.queue.drain() }},
		{Cmd: objc.RegisterName("windowWillClose:"), Fn: func(_ objc.ID, _ objc.SEL, _ objc.ID) {
			w.dispatchMu.Lock()
			w.closed = true
			w.queue.close()
			w.dispatchMu.Unlock()
			send(w.app, "stop:", objc.ID(0))
		}},
	})
	if err != nil {
		return err
	}
	w.delegate = send(send(objc.ID(class), "alloc"), "init")
	defer func() {
		w.dispatchMu.Lock()
		defer w.dispatchMu.Unlock()
		w.closed = true
		w.queue.close()
		send(w.delegate, "release")
	}()
	send(w.app, "setActivationPolicy:", 0)
	w.window = send(send(cocoaClass("NSWindow"), "alloc"), "initWithContentRect:styleMask:backing:defer:", rect(0, 0, macWidth, macHeight), 7, 2, false)
	defer send(w.window, "release")
	send(w.window, "setReleasedWhenClosed:", false)
	send(w.window, "setTitle:", cocoaString("Dagami Agent Proxy"))
	send(w.window, "setDelegate:", w.delegate)
	ready(w)
	send(w.window, "center")
	send(w.window, "makeKeyAndOrderFront:", objc.ID(0))
	send(w.app, "activateIgnoringOtherApps:", true)
	send(w.app, "run")
	return nil
}

func (w *cocoaWindow) post(job func()) {
	w.dispatchMu.Lock()
	defer w.dispatchMu.Unlock()
	if w.closed {
		return
	}
	if !w.queue.push(job) {
		return
	}
	runtime.LockOSThread()
	defer runtime.UnlockOSThread()
	pool := cocoaNew("NSAutoreleasePool")
	defer send(pool, "drain")
	send(w.delegate, "performSelectorOnMainThread:withObject:waitUntilDone:", objc.RegisterName("dagamiDispatch:"), objc.ID(0), false)
}

func (w *cocoaWindow) clicked(sender objc.ID) {
	index := objc.Send[int](sender, objc.RegisterName("tag"))
	selected := w.selected
	values := make([]string, len(w.fields))
	if len(w.fields) > 0 {
		send(w.window, "makeFirstResponder:", objc.ID(0))
	}
	for i, field := range w.fields {
		values[i] = objc.Send[string](send(field, "stringValue"), objc.RegisterName("UTF8String"))
	}
	if index >= 0 && index < len(w.actions) {
		w.actions[index].click(selected, values)
	}
}

func (w *cocoaWindow) add(widget objc.ID, frame macRect) {
	send(widget, "setFrame:", frame)
	send(w.root, "addSubview:", widget)
}

func (w *cocoaWindow) buttons(buttons []button, y float64) {
	x := 20.0
	for _, item := range buttons {
		width := float64(min(macWidth-40, max(94, utf8.RuneCountInString(item.label)*7+18)))
		if x+width > macWidth-20 {
			x, y = 20, y+34
		}
		widget := send(cocoaClass("NSButton"), "buttonWithTitle:target:action:", cocoaString(item.label), w.delegate, objc.RegisterName("dagamiClick:"))
		send(widget, "setFont:", send(cocoaClass("NSFont"), "systemFontOfSize:", 13.0))
		send(widget, "setBezelStyle:", 1)
		if strings.HasPrefix(item.label, "☑ ") || strings.HasPrefix(item.label, "☐ ") {
			send(widget, "setButtonType:", 3)
			send(widget, "setTitle:", cocoaString(strings.TrimPrefix(strings.TrimPrefix(item.label, "☑ "), "☐ ")))
			state := 0
			if strings.HasPrefix(item.label, "☑ ") {
				state = 1
			}
			send(widget, "setState:", state)
		}

		send(widget, "setTag:", len(w.actions))
		w.actions = append(w.actions, item)
		w.add(widget, w.frame(x, y, width, 30))
		x += width + 6
	}
}

func (w *cocoaWindow) show(v view) {
	pool := cocoaNew("NSAutoreleasePool")
	defer send(pool, "drain")
	w.actions, w.fields, w.listRows = nil, nil, nil
	w.selected = -1
	w.selectionLabel = 0
	w.listItems, w.listKeys = nil, nil
	w.listTitle = ""
	actionY := 214.0
	if len(v.items) > 0 {
		actionY = 448
	}
	if len(v.fields) > 0 {
		actionY = float64(173 + len(v.fields)*68)
	}
	if v.report != "" {
		actionY = max(actionY, 428)
	}
	rows := 1
	x := 20
	for _, item := range v.actions {
		width := min(macWidth-40, max(94, utf8.RuneCountInString(item.label)*7+18))
		if x+width > macWidth-20 {
			rows++
			x = 20
		}
		x += width + 6
	}
	w.documentHeight = float64(max(macHeight, int(actionY)+rows*34+30))
	w.root = cocoaNew("NSView")
	send(w.root, "setFrame:", macRect{Size: macSize{macWidth, w.documentHeight}})
	scroll := cocoaNew("NSScrollView")
	send(scroll, "setHasVerticalScroller:", true)
	send(scroll, "setHasHorizontalScroller:", false)
	send(scroll, "setBackgroundColor:", send(cocoaClass("NSColor"), "windowBackgroundColor"))
	send(scroll, "setDocumentView:", w.root)
	send(w.window, "setContentView:", scroll)
	send(scroll, "release")
	defer send(w.root, "release")
	w.buttons(v.nav, 15)
	title := send(cocoaClass("NSTextField"), "labelWithString:", cocoaString(v.title))
	send(title, "setFont:", send(cocoaClass("NSFont"), "boldSystemFontOfSize:", 20.0))
	w.add(title, w.frame(20, 62, 900, 28))
	detail := send(cocoaClass("NSTextField"), "wrappingLabelWithString:", cocoaString(v.detail))
	send(detail, "setTextColor:", send(cocoaClass("NSColor"), "secondaryLabelColor"))
	w.add(detail, w.frame(20, 100, 900, 44))
	if len(v.items) > 0 {
		w.showList(v)
	}
	for i, field := range v.fields {
		y := float64(153 + i*68)
		label := send(cocoaClass("NSTextField"), "labelWithString:", cocoaString(field.label))
		entry := send(cocoaClass("NSTextField"), "textFieldWithString:", cocoaString(field.value))
		if field.private() {
			entry = send(cocoaClass("NSSecureTextField"), "textFieldWithString:", cocoaString(field.value))
		}
		w.add(label, w.frame(20, y, 900, 22))
		send(entry, "setBezeled:", true)
		send(entry, "setBezelStyle:", 1)
		w.add(entry, w.frame(20, y+25, 900, 28))
		w.fields = append(w.fields, entry)
	}
	if v.report != "" {
		scroll := cocoaNew("NSScrollView")
		send(scroll, "setHasVerticalScroller:", true)
		send(scroll, "setBorderType:", 1)
		text := send(send(cocoaClass("NSTextView"), "alloc"), "initWithFrame:", macRect{Size: macSize{880, 252}})
		send(text, "setEditable:", false)
		send(text, "setFont:", send(cocoaClass("NSFont"), "monospacedSystemFontOfSize:weight:", 12.0, 0.0))
		send(text, "setVerticallyResizable:", true)
		send(text, "setString:", cocoaString(v.report))
		send(scroll, "setDocumentView:", text)
		w.add(scroll, w.frame(20, 148, 900, 256))
		send(text, "release")
		send(scroll, "release")
	}
	w.buttons(v.actions, actionY)
	if len(w.fields) > 0 {
		send(w.window, "makeFirstResponder:", w.fields[0])
	}
}

func (w *cocoaWindow) frame(x, y, width, height float64) macRect {
	return macRect{macPoint{x, w.documentHeight - y - height}, macSize{width, height}}
}
func (w *cocoaWindow) activate() {
	send(w.window, "makeKeyAndOrderFront:", objc.ID(0))
	send(w.app, "activateIgnoringOtherApps:", true)
}

func (w *cocoaWindow) selectRow(index int) {
	if index < 0 || index >= len(w.listRows) {
		return
	}
	previous := w.selected
	w.selected = index
	if w.savedSelection == nil {
		w.savedSelection = map[string]string{}
	}
	w.savedSelection[w.listTitle] = w.listKeys[index]
	if w.selectionLabel != 0 {
		prefix := "Выбрано: "
		if w.listTitle == "Приложения" {
			prefix = "Выбрано приложение: "
		}
		send(w.selectionLabel, "setStringValue:", cocoaString(prefix+strings.SplitN(w.listItems[index], "  ·  ", 2)[0]))
	}
	for pos, i := range []int{previous, index} {
		if pos == 0 && previous == index {
			continue
		}
		if i < 0 || i >= len(w.listRows) {
			continue
		}
		row := w.listRows[i]
		state := 0
		if i == index {
			state = 1
		}
		send(row, "setState:", state)
		font := "systemFontOfSize:"
		if state == 1 {
			font = "boldSystemFontOfSize:"
		}
		send(row, "setFont:", send(cocoaClass("NSFont"), font, 13.0))
	}
}

func (w *cocoaWindow) showList(v view) {
	w.listItems = append([]string(nil), v.items...)
	w.listTitle = v.title
	w.listKeys = append([]string(nil), v.items...)
	if len(v.itemIDs) == len(v.items) {
		w.listKeys = append([]string(nil), v.itemIDs...)
	}
	for i, key := range w.listKeys {
		if saved, ok := w.savedSelection[v.title]; len(v.itemIDs) > 0 && ok && key == saved {
			v.selected = i
			break
		}
	}
	w.selectionLabel = send(cocoaClass("NSTextField"), "labelWithString:", cocoaString("Выберите строку списка"))
	send(w.selectionLabel, "setFont:", send(cocoaClass("NSFont"), "boldSystemFontOfSize:", 13.0))
	w.add(w.selectionLabel, w.frame(20, 152, 900, 22))

	scroll := cocoaNew("NSScrollView")
	defer send(scroll, "release")
	send(scroll, "setHasVerticalScroller:", true)
	send(scroll, "setAutohidesScrollers:", true)
	send(scroll, "setBorderType:", 1)
	document := cocoaNew("NSView")
	defer send(document, "release")
	height := float64(max(macListHeight, len(v.items)*macListRowHeight))
	send(document, "setFrame:", macRect{Size: macSize{880, height}})
	for i, item := range v.items {
		row := send(cocoaClass("NSButton"), "buttonWithTitle:target:action:", cocoaString("   "+item), w.delegate, objc.RegisterName("dagamiSelect:"))
		if i < len(v.itemPaths) && v.itemPaths[i] != "" {
			send(row, "setToolTip:", cocoaString(v.itemPaths[i]))
		}
		send(row, "setButtonType:", 2) // Push-on/push-off; selection is managed explicitly.
		send(row, "setBezelStyle:", 6)
		send(row, "setAlignment:", 0)
		send(row, "setFont:", send(cocoaClass("NSFont"), "systemFontOfSize:", 13.0))
		send(row, "setTag:", i)
		send(row, "setFrame:", macRect{Origin: macPoint{4, height - float64((i+1)*macListRowHeight) + 1}, Size: macSize{872, macListRowHeight - 2}})
		send(document, "addSubview:", row)
		w.listRows = append(w.listRows, row)
	}
	send(scroll, "setDocumentView:", document)
	w.add(scroll, w.frame(20, 180, 900, macListHeight))
	w.selectRow(v.selected)
	selected := max(0, min(v.selected, len(v.items)-1))
	send(document, "scrollRectToVisible:", macRect{Origin: macPoint{0, height - float64((selected+1)*macListRowHeight)}, Size: macSize{880, macListRowHeight}})
}
