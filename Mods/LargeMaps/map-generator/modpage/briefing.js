"use strict";

const layouts = {
  "1v1": {name:"Twin Oases", summary:"Two mirrored keeps face each other across the river.", sides:["Keep 1","Keep 2"], seats:[[224,399],[575,399]], team:1},
  "2v2": {name:"Four Crowns", summary:"Each pair holds one bank with matching approaches to the crossings.", sides:["Keeps 1–2","Keeps 3–4"], seats:[[224,312],[224,487],[575,312],[575,487]], team:2},
  "2v4": {name:"Six Lords Crossing", summary:"Two defenders each start with a second economy. Four attackers hold the opposite bank.", sides:["Defenders · keeps 1–2","Attackers · keeps 3–6"], seats:[[224,320],[224,479],[525,232],[525,567],[619,350],[619,449]], team:2}
};
const canvas = document.querySelector("canvas");
const pen = canvas.getContext("2d");
const crossings = document.querySelector("#rivers");
let preset = "2v4";
let landscape = "classic";
const features = {
  reedwater: {name:"Reedwater Fords",summary:"Three shallow crossings link the banks. Look for farmland and timber along the river bends."},
  caravan: {name:"Caravan Wells",summary:"Follow the road to the two oases. The northern stop has iron and the southern stop has quarry stone."},
  thornwatch: {name:"Thornwatch Marches",summary:"Keep 1 holds the marsh causeways. Keep 2 stands on a flat hilltop. Scattered trees and scrub fill the open country."}
};

function draw() {
  const layout = layouts[preset];
  const detail = features[landscape] || layout;
  document.querySelector("#title").textContent = detail.name;
  document.querySelector("#summary").textContent = detail.summary;
  document.querySelector("#feature").textContent = landscape==="thornwatch"?"Show defenses":landscape==="caravan"?"Show deposits":"Show crossings";
  document.querySelector("#first").textContent = layout.sides[0];
  document.querySelector("#second").textContent = layout.sides[1];
  pen.clearRect(0,0,420,340);
  pen.save();
  pen.translate(210,170);
  pen.scale(.49,.40);
  pen.translate(-400,-400);
  pen.beginPath();
  for (const [x,y] of [[400,10],[794,400],[400,790],[6,400]]) pen.lineTo(x,y);
  pen.closePath();
  pen.fillStyle="#50513a"; pen.fill(); pen.strokeStyle="#a79b6c"; pen.lineWidth=2; pen.stroke(); pen.clip();
  pen.lineWidth=1; pen.strokeStyle="#c7b68835";
  for(let i=-800;i<=1600;i+=60) {
    pen.beginPath();pen.moveTo(i,0);pen.lineTo(i+800,800);pen.moveTo(i,0);pen.lineTo(i-800,800);pen.stroke();
  }
  if (landscape==="thornwatch") {
    if (crossings.checked) {
      const [mx,my]=layout.seats[0], [hx,hy]=layout.seats[1];
      for(const offset of [0,Math.PI]) {
        pen.beginPath();pen.ellipse(mx,my,92,67,0,.29+offset,2.85+offset);
        pen.strokeStyle="#829164";pen.lineWidth=22;pen.stroke();
        pen.strokeStyle="#628983";pen.lineWidth=8;pen.stroke();
      }
      for(const r of [54,41,30]) {
        pen.beginPath();pen.ellipse(hx,hy,r,r*.74,0,0,Math.PI*2);
        pen.lineWidth=4;pen.strokeStyle="#c5ac82";pen.stroke();
      }
    }
  } else if (landscape==="caravan") {
    pen.beginPath();pen.moveTo(120,440);pen.quadraticCurveTo(260,380,380,290);
    pen.quadraticCurveTo(354,400,374,513);pen.quadraticCurveTo(520,490,670,402);
    pen.lineWidth=14;pen.strokeStyle="#b4936f";pen.stroke();
    for (const [x,y,color] of [[380,290,"#715758"],[374,513,"#a19986"]]) {
      pen.fillStyle="#9daa67";pen.beginPath();pen.ellipse(x-21,y,17,10,-.4,0,Math.PI*2);pen.fill();
      if (crossings.checked) {pen.fillStyle=color;pen.fillRect(x+12,y+4,16,12);}
    }
  } else {
    const riverX = y => 400 + Math.sin(y/70)*(landscape==="reedwater"?38:11);
    pen.beginPath();
    for(let y=0;y<=800;y+=4) pen.lineTo(riverX(y),y);
    pen.lineWidth=20; pen.strokeStyle="#88a49a"; pen.stroke();
    if(crossings.checked) {
      for(const y of (preset==="2v4" || landscape==="reedwater"?[289,400,511]:[289,511])) {
        pen.save();pen.translate(riverX(y),y);
        pen.fillStyle="#8c7951";pen.fillRect(-26,-10,52,20);pen.strokeStyle="#deca94";pen.lineWidth=3;
        pen.strokeRect(-26,-10,52,20);pen.restore();
      }
    }
  }
  layout.seats.forEach(([x,y],i)=>{
    pen.save();pen.translate(x,y);pen.scale(1,1.22);pen.rotate(Math.PI/4);
    pen.fillStyle=i<layout.team?"#e9c77f":"#c07a5e";pen.strokeStyle="#302b21";pen.lineWidth=3;
    pen.fillRect(-20,-20,40,40);pen.strokeRect(-20,-20,40,40);pen.rotate(-Math.PI/4);
    pen.font="bold 27px Georgia";pen.fillStyle="#27251d";pen.textAlign="center";pen.textBaseline="middle";
    pen.fillText(String(i+1),0,1);pen.restore();
  });
  pen.restore();
}
crossings.onchange = draw;
document.addEventListener("keydown",event=>{
  if(event.key==="Escape") parent.postMessage({type:"crusader:close"},"*");
});
window.addEventListener("message",event=>{
  if(event.source===parent && event.data?.type==="crusader:context" && Object.hasOwn(layouts,event.data.preset)) {
    preset=event.data.preset;landscape=event.data.landscape || "classic";draw();
  }
});
new ResizeObserver(()=>parent.postMessage({type:"crusader:resize",height:Math.ceil(document.querySelector("main").getBoundingClientRect().height)+1},"*")).observe(document.querySelector("main"));
draw();
