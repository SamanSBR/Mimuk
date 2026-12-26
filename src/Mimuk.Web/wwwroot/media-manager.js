export function bindDrop(){
  for(const zone of document.querySelectorAll('.image-dropzone')){
    if(zone.dataset.dropBound)continue;
    zone.dataset.dropBound='true';
    const input=zone.querySelector('input[type=file]');
    zone.addEventListener('dragover',event=>{if([...event.dataTransfer.types].includes('Files'))event.preventDefault()});
    zone.addEventListener('drop',event=>{if(![...event.dataTransfer.types].includes('Files'))return;event.preventDefault();const transfer=new DataTransfer();for(const file of event.dataTransfer.files)transfer.items.add(file);input.files=transfer.files;input.dispatchEvent(new Event('change',{bubbles:true}))});
  }
}
export function previews(){const input=document.querySelector('.image-dropzone input[type=file]');return input?[...input.files].map(file=>URL.createObjectURL(file)):[]}
export function revoke(url){URL.revokeObjectURL(url)}
export function clickPicker(){document.querySelector('.hidden-file-picker[type=file], .hidden-file-picker input[type=file]')?.click()}
